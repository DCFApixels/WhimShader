// Priority invalidation adapted from WhimTex ShaderGraphWindow.Canvas.cs.
// Copyright (c) 2026 Mikhail. MIT. See ../Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using UnityEditor.Experimental.GraphView;
using UnityEditor.ShaderGraph;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderPreviewService
    {
        // Entry owns the dirty flags. These collections hold references only, never
        // texture pairs, materials, snapshots of settings or per-frame delegates.
        readonly HashSet<Entry> active = new(), animated = new(), geometryChanges = new();
        readonly List<Entry> visible = new(), work = new();
        readonly HashSet<AbstractMaterialNode> directNodes = new();
        Rect lastViewport;
        Matrix4x4 lastTransform;
        float lastDensity;
        int resourceCursor;
        bool viewportDirty = true, orderDirty, pruneWork;
        double priorityDeadline = double.PositiveInfinity, nextAnimation = double.PositiveInfinity;
        int visibilityChecks, priorityUpdates, animationScans;

        void RememberLocation()
        {
            if (edits.Count == 0) return;
            Vector2 sum = default;
            int count = 0;
            foreach (var node in edits)
            {
                if (!watched.Contains(node)) continue;
                sum += node.drawState.position.center;
                count++;
            }
            if (count == 0) return;
            var position = sum / count;
            if (!hasEditPosition || editPosition != position || !directNodes.SetEquals(edits) || now >= recentEditUntil)
            {
                directNodes.Clear();
                directNodes.UnionWith(edits);
                orderDirty = true;
                nextAnimation = 0;
            }
            editPosition = position;
            recentEditUntil = now + .3;
            hasEditPosition = true;
        }

        void Enqueue(Entry entry)
        {
            if (entry.visibleIndex >= 0 && entry.error == null && active.Add(entry)) orderDirty = true;
        }

        void Dequeue(Entry entry)
        {
            if (!active.Remove(entry)) return;
            pruneWork = true;
            if (entry.rank == -1) orderDirty = true;
            entry.waitSince = 0;
        }

        // GraphView pans and zooms by transforming the content container. UITK
        // does not send GeometryChangedEvent to all descendants for a transform.
        void RefreshVisibility(float density)
        {
            var bounds = viewport.worldBound;
            var transform = editor.graphView.contentViewContainer.worldTransform;
            if (viewportDirty || bounds != lastViewport || !transform.Equals(lastTransform) || density != lastDensity)
            {
                viewportDirty = false;
                lastViewport = bounds;
                lastTransform = transform;
                lastDensity = density;
                foreach (var entry in entries.Values) CheckVisibility(entry);
            }
            else if (geometryChanges.Count != 0)
            {
                foreach (var entry in geometryChanges) CheckVisibility(entry);
            }
            else return;
            geometryChanges.Clear();
            // Drop the oldest hidden entries only after returning entries have
            // reclaimed their textures, independent of the dictionary order.
            TrimHidden(transit);
            TrimHidden(working);
        }

        void CheckVisibility(Entry entry)
        {
            visibilityChecks++;
            entry.expanded = entry.node.previewExpanded;
            if (entry.Visible)
            {
                if (entry.visibleIndex < 0)
                {
                    ForgetHidden(entry);
                    entry.visibleIndex = visible.Count;
                    visible.Add(entry);
                    entry.visibleSince = now;
                    UpdateAnimation(entry);
                }
                if (entry.NeedsUpdate(lastDensity)) Enqueue(entry);
                else Dequeue(entry);
                return;
            }

            if (entry.visibleIndex >= 0)
            {
                if (entry.waitSince != 0 && entry.error == null) entry.Message(null);
                entry.longVisit |= now - entry.visibleSince >= WorkingSeconds;
                LeaveView(entry);
            }
            if (!entry.retained && (entry.shader != null || entry.raw != null || entry.display != null))
            {
                (entry.longVisit ? working : transit).Add(entry);
                entry.retained = true;
            }
        }

        void LeaveView(Entry entry)
        {
            Dequeue(entry);
            animated.Remove(entry);
            int index = entry.visibleIndex;
            if (index < 0) return;
            var last = visible[visible.Count - 1];
            visible[index] = last;
            last.visibleIndex = index;
            visible.RemoveAt(visible.Count - 1);
            entry.visibleIndex = -1;
        }

        void ForgetHidden(Entry entry)
        {
            if (!entry.retained) return;
            (entry.longVisit ? working : transit).Remove(entry);
            entry.retained = false;
        }

        static void TrimHidden(List<Entry> hidden)
        {
            int excess = hidden.Count - RecentLimit;
            if (excess <= 0) return;
            for (int i = 0; i < excess; i++)
            {
                hidden[i].retained = false;
                hidden[i].Evict();
            }
            hidden.RemoveRange(0, excess);
        }

        void UpdateAnimation(Entry entry)
        {
            if (entry.isFinal || entry.visibleIndex < 0) return;
            if (!entry.timed) animated.Remove(entry);
            else if (animated.Add(entry)) nextAnimation = 0;
        }

        void QueueAnimation(double interval)
        {
            if (animationDelay != interval)
            {
                animationDelay = interval;
                nextAnimation = 0;
            }
            if (animated.Count == 0 || now < nextAnimation) return;
            animationScans++;
            nextAnimation = double.PositiveInfinity;
            foreach (var entry in animated)
            {
                if (entry.error != null || active.Contains(entry)) continue;
                if (entry.TimeDue) Enqueue(entry);
                else nextAnimation = Math.Min(nextAnimation, entry.NextFrame);
            }
        }

        void PrepareQueue(float density, double interval)
        {
            RememberLocation();
            RefreshVisibility(density);
            // Lost GPU targets have no UITK event. Inspect one resident pair per
            // tick so recovery does not require polling every idle node.
            if (visible.Count != 0)
            {
                if (resourceCursor >= visible.Count) resourceCursor = 0;
                var entry = visible[resourceCursor++];
                if (entry.raw is not null && entry.MissingTargets(density)) Enqueue(entry);
            }
            QueueAnimation(interval);
            UpdatePriorities();
        }

        void UpdatePriorities()
        {
            if (!orderDirty && now < priorityDeadline)
            {
                if (pruneWork)
                {
                    int keep = 0;
                    for (int i = 0; i < work.Count; i++)
                        if (active.Contains(work[i])) work[keep++] = work[i];
                    work.RemoveRange(keep, work.Count - keep);
                    pruneWork = false;
                }
                return;
            }

            orderDirty = pruneWork = false;
            priorityDeadline = double.PositiveInfinity;
            work.Clear();
            if (active.Count == 0) return;
            priorityUpdates++;
            Entry primary = null;
            foreach (var entry in active)
            {
                if (entry.waitSince == 0) entry.waitSince = now;
                double overdue = entry.waitSince + MaxWait;
                entry.rank = now >= overdue ? 0 : entry.direct ? 1 : 2;
                if (entry.rank != 0) priorityDeadline = Math.Min(priorityDeadline, overdue);
                entry.distance = hasEditPosition ? (entry.node.drawState.position.center - editPosition).sqrMagnitude : 0;
                if (entry.direct && (primary == null || entry.distance < primary.distance)) primary = entry;
                work.Add(entry);
            }
            // Reserve one turn for the closest recent edit. Older requests can
            // overtake every other preview, including continuously animated ones.
            if (primary != null && now < recentEditUntil)
            {
                primary.rank = -1;
                priorityDeadline = Math.Min(priorityDeadline, recentEditUntil);
            }
            // New arrivals can already be in priority order (notably a batch
            // of animated nodes with the same deadline and no recent edit).
            for (int i = 1; i < work.Count; i++)
                if (CompareWork(work[i - 1], work[i]) > 0)
                {
                    work.Sort(CompareWork);
                    break;
                }
        }

        void ClearQueue()
        {
            active.Clear(); animated.Clear(); geometryChanges.Clear(); directNodes.Clear();
            visible.Clear(); work.Clear(); working.Clear(); transit.Clear();
        }

        sealed partial class Entry
        {
            internal int visibleIndex = -1;
            internal bool retained, expanded;
            VisualElement nodeView, previewView;

            internal void WatchGeometry()
            {
                nodeView = surface.GetFirstAncestorOfType<Node>();
                // A history restore may retire the presentation before the old
                // entry hands its textures to the replacement and unregisters.
                previewView = context.View;
                nodeView?.RegisterCallback<GeometryChangedEvent>(GeometryChanged);
                previewView?.RegisterCallback<GeometryChangedEvent>(GeometryChanged);
                surface.RegisterCallback<GeometryChangedEvent>(GeometryChanged);
                surface.RegisterCallback<AttachToPanelEvent>(Attached);
                surface.RegisterCallback<DetachFromPanelEvent>(Detached);
                owner.geometryChanges.Add(this);
            }

            void GeometryChanged(GeometryChangedEvent evt)
            {
                owner.geometryChanges.Add(this);
                if (owner.active.Contains(this)) owner.orderDirty = true;
            }
            void Attached(AttachToPanelEvent evt) => owner.geometryChanges.Add(this);
            void Detached(DetachFromPanelEvent evt) => owner.geometryChanges.Add(this);

            void StopWatching()
            {
                if (isFinal) return;
                nodeView?.UnregisterCallback<GeometryChangedEvent>(GeometryChanged);
                previewView?.UnregisterCallback<GeometryChangedEvent>(GeometryChanged);
                surface.UnregisterCallback<GeometryChangedEvent>(GeometryChanged);
                surface.UnregisterCallback<AttachToPanelEvent>(Attached);
                surface.UnregisterCallback<DetachFromPanelEvent>(Detached);
                owner.geometryChanges.Remove(this);
                owner.LeaveView(this);
                owner.ForgetHidden(this);
            }
        }
    }
}
