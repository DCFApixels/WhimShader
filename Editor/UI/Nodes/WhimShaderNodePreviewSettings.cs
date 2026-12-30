using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    internal enum WhimShaderPreviewMode { Flat, Height, ThreeD, Inherit }
    internal enum WhimShaderPreviewChannel { RGBA, R, G, B, A }

    [Serializable]
    internal struct WhimShaderNodePreviewSettings
    {
        public WhimShaderPreviewMode mode;
        internal PreviewMode NativeMode => mode switch
        {
            WhimShaderPreviewMode.Inherit => PreviewMode.Inherit,
            WhimShaderPreviewMode.ThreeD => PreviewMode.Preview3D,
            _ => PreviewMode.Preview2D
        };
        internal static WhimShaderPreviewMode FromNative(PreviewMode mode) => mode switch
        {
            PreviewMode.Preview3D => WhimShaderPreviewMode.ThreeD,
            PreviewMode.Preview2D => WhimShaderPreviewMode.Flat,
            _ => WhimShaderPreviewMode.Inherit
        };
        public WhimShaderPreviewChannel channel;
        public int outputSlotId;
        // Encoded defaults keep default(struct) and pre-existing graph entries backward compatible.
        // Zero-initialized serialized storage means legacy channel, .25 height and textured height.
        [SerializeField] int m_ChannelMaskPlusOne;
        [SerializeField] float m_HeightScale;
        [SerializeField] bool m_HasHeightScale;
        [SerializeField] bool m_HeightTextureDisabled;
        public HeightPreviewRenderer.Channel heightChannel;
        public bool highlightOutOfRange;

        public int channelMask
        {
            get => m_ChannelMaskPlusOne - 1;
            set => m_ChannelMaskPlusOne = Mathf.Clamp(value, -1, 15) + 1;
        }
        public int EffectiveMask => channelMask >= 0 ? channelMask : channel switch
        {
            WhimShaderPreviewChannel.R => 1, WhimShaderPreviewChannel.G => 2,
            WhimShaderPreviewChannel.B => 4, WhimShaderPreviewChannel.A => 8, _ => 15
        };
        public float heightScale
        {
            get => m_HasHeightScale ? m_HeightScale : .25f;
            set { m_HeightScale = float.IsFinite(value) ? Mathf.Clamp(value, -4, 4) : .25f; m_HasHeightScale = true; }
        }
        public bool heightTexture { get => !m_HeightTextureDisabled; set => m_HeightTextureDisabled = !value; }
    }

    // Resolve each shared input once per batch, including nodes without a preview view.
    internal sealed class WhimShaderPreviewModes
    {
        internal WhimCustomPass AutoPass { get; set; }
        readonly Dictionary<AbstractMaterialNode, WhimShaderPreviewMode> resolved = new();
        readonly List<IEdge> edges = new();

        internal void Clear() => resolved.Clear();

        internal WhimShaderPreviewMode Resolve(AbstractMaterialNode node)
        {
            if (resolved.TryGetValue(node, out var result)) return result;
            var preference = node.m_PreviewMode == PreviewMode.Inherit ? node.previewMode : node.m_PreviewMode;
            if (preference != PreviewMode.Inherit)
                return resolved[node] = WhimShaderNodePreviewSettings.FromNative(preference);

            // A temporarily incomplete graph during an edit can contain a cycle.
            resolved[node] = WhimShaderPreviewMode.Flat;
            if (node is CustomInterpolatorNode { e_targetBlockNode: { } block } &&
                Resolve(block) == WhimShaderPreviewMode.ThreeD)
                return resolved[node] = WhimShaderPreviewMode.ThreeD;

            int? selected = node switch
            {
                WhimShaderRerouteNode route => route.Selected,
                WhimShaderPassSwitchNode pass => pass.ResolvePreviewInput(AutoPass),
                _ => null
            };
            int start = edges.Count;
            node.owner?.GetEdges(node, edges);
            int end = edges.Count;
            try
            {
                for (int i = start; i < end; i++)
                {
                    var edge = edges[i];
                    if (edge.inputSlot.node != node || (selected.HasValue && edge.inputSlot.slotId != selected)) continue;
                    if (edge.outputSlot.node is { } parent && Resolve(parent) == WhimShaderPreviewMode.ThreeD)
                        return resolved[node] = WhimShaderPreviewMode.ThreeD;
                }
                return WhimShaderPreviewMode.Flat;
            }
            finally { edges.RemoveRange(start, end - start); }
        }
    }

    // Native MultiJson stores this node with the graph. No generated slots/code or external settings asset.
    [Serializable]
    internal sealed class WhimShaderNodePresentationMetadata : AbstractMaterialNode
    {
        internal const string FinalId = "$final";
        [Serializable]
        internal sealed class Entry
        {
            public string nodeId;
            public WhimShaderNodePreviewSettings settings;
        }

        [Serializable]
        internal sealed class NoteHue { public string noteId; public float shift; }
        [SerializeField] internal List<NoteHue> noteHues = new();

        internal static WhimShaderNodePresentationMetadata GetOrCreate(GraphData graph)
        {
            var metadata = graph.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault();
            if (metadata == null) { metadata = new WhimShaderNodePresentationMetadata(); graph.AddNode(metadata); }
            return metadata;
        }

        [SerializeField] internal List<Entry> previews = new();
        [Serializable]
        internal sealed class AuthoringName { public string name, nodeId; }
        [SerializeField] internal List<AuthoringName> authoringNames = new();
        [SerializeField] internal List<AuthoringName> authoringParameters = new();
        public WhimShaderNodePresentationMetadata() { name = string.Empty; }
        internal override bool ExposeToSearcher => false;
        public override bool hasPreview => false;
        public override bool canSetPrecision => false;
        public override bool canDeleteNode => false;
        public override bool canCutNode => false;
        public override bool canCopyNode => false;

        internal static WhimShaderNodePreviewSettings Read(AbstractMaterialNode node)
        {
            if (node == null) return default;
            var metadata = node.owner?.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault();
            var entry = metadata?.previews?.FirstOrDefault(item => item != null && item.nodeId == node.objectId);
            return entry?.settings ?? new WhimShaderNodePreviewSettings
            {
                mode = WhimShaderNodePreviewSettings.FromNative(node.m_PreviewMode),
                outputSlotId = node.GetOutputSlots<MaterialSlot>().FirstOrDefault()?.id ?? 0
            };
        }

        // Older WhimShader files saved manual choices only in presentation metadata.
        // Mirror them to the native Inspector without baking any inherited result.
        internal static void Prepare(GraphData graph)
        {
            var entries = graph.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault()?.previews;
            if (entries == null) return;
            foreach (var entry in entries)
                if (entry != null && !string.IsNullOrEmpty(entry.nodeId) && entry.nodeId != FinalId &&
                    graph.GetNodeFromId(entry.nodeId) is { } node)
                    node.m_PreviewMode = entry.settings.NativeMode;
        }

        internal static void InspectorChanged(AbstractMaterialNode node)
        {
            var entry = node.owner.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault()?.previews?
                .FirstOrDefault(p => p != null && p.nodeId == node.objectId);
            if (entry != null && entry.settings.NativeMode != node.m_PreviewMode)
                entry.settings.mode = WhimShaderNodePreviewSettings.FromNative(node.m_PreviewMode);
        }

        internal static void Write(AbstractMaterialNode node, WhimShaderNodePreviewSettings settings)
            => Write(node.owner, node.objectId, settings);

        internal static WhimShaderNodePreviewSettings ReadFinal(GraphData graph)
        {
            var metadata = graph.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault();
            return metadata?.previews?.FirstOrDefault(item => item != null && item.nodeId == FinalId)?.settings ?? default;
        }

        internal static void WriteFinal(GraphData graph, WhimShaderNodePreviewSettings settings)
            => Write(graph, FinalId, settings);

        static void Write(GraphData graph, string id, WhimShaderNodePreviewSettings settings)
        {
            if (graph?.owner == null) return;
            graph.owner.RegisterCompleteObjectUndo("Change Node Preview Presentation");
            if (id != FinalId && graph.GetNodeFromId(id) is { } node) node.m_PreviewMode = settings.NativeMode;
            var metadata = GetOrCreate(graph);
            metadata.previews ??= new();
            metadata.previews.RemoveAll(item => item == null || string.IsNullOrEmpty(item.nodeId) || item.nodeId != FinalId && graph.GetNodeFromId(item.nodeId) == null);
            var entry = metadata.previews.FirstOrDefault(item => item.nodeId == id);
            if (entry == null) { entry = new Entry { nodeId = id }; metadata.previews.Add(entry); }
            entry.settings = settings;
            metadata.Dirty(ModificationScope.Layout);
            graph.owner.isDirty = true;
        }
    }
}
