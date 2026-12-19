// Adapted from WhimTex ShaderGraphWindow.Clipboard.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using Presentation = DCFApixels.WhimShader.WhimShaderNodePresentationMetadata;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        // Keep Unity's multi-object clipboard intact. It ignores the extra field in
        // the root record, so native Shader Graph can still consume the fragment.
        const string ClipboardKey = "whimShaderV1";
        [Serializable]
        sealed class ClipboardData
        {
            public string source;
            public List<Presentation.Entry> previews = new();
            public List<Presentation.NoteHue> hues = new();
            public WhimShaderParameterLayout layout;
        }

        void BindClipboard()
        {
            var view = editor.graphView;
            var serialize = view.serializeGraphElements;
            var paste = view.unserializeAndPaste;
            view.serializeGraphElements = elements => PackClipboard(serialize(elements));
            view.unserializeAndPaste = (name, raw) =>
            {
                if (!Editable) return;
                if (!PasteClipboard(name, raw)) paste(name, raw);
            };
        }

        static JObject ClipboardRoot(string raw)
        {
            using var reader = new JsonTextReader(new StringReader(raw)) { DateParseHandling = DateParseHandling.None };
            return JObject.Load(reader);
        }

        static string[] ClipboardIds(JObject root, string key) =>
            root[key]?.Select(x => (string)x["m_Id"]).ToArray() ?? Array.Empty<string>();

        string PackClipboard(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            JObject root;
            try { root = ClipboardRoot(raw); }
            catch (JsonException) { return raw; }
            var data = new ClipboardData { source = Graph.assetGuid };
            var metadata = Graph.GetNodes<Presentation>().FirstOrDefault();
            if (metadata != null)
            {
                var nodes = ClipboardIds(root, "m_Nodes").ToHashSet();
                var notes = ClipboardIds(root, "m_StickyNotes").ToHashSet();
                data.previews.AddRange(metadata.previews.Where(x => x != null && nodes.Contains(x.nodeId)));
                data.hues.AddRange(metadata.noteHues.Where(x => x != null && notes.Contains(x.noteId)));
            }
            var ids = root["m_MetaPropertyIds"]?.Values<string>().ToHashSet();
            if (ids?.Count > 0)
            {
                var layout = WhimShaderParameterLayoutNode.Find(Graph)?.layout?.Copy() ?? WhimShaderParameterLayout.FromGraph(Graph);
                if (layout.Supported)
                {
                    layout.Normalize(Graph);
                    KeepParameterPaths(layout, ids);
                    data.layout = layout;
                }
            }
            if (data.previews.Count + data.hues.Count == 0 && data.layout == null) return raw;
            return raw.Insert(raw.IndexOf('{') + 1, "\"" + ClipboardKey + "\":" + JsonUtility.ToJson(data) + ",");
        }

        static void KeepParameterPaths(WhimShaderParameterLayout layout, HashSet<string> properties)
        {
            var keep = new HashSet<string>();
            foreach (var item in layout.items)
            {
                if (item.kind != WhimShaderParameterItemKind.Parameter || !properties.Contains(item.propertyId)) continue;
                for (var ancestor = item; ancestor != null && keep.Add(ancestor.id); ancestor = layout.Find(ancestor.parentId)) { }
            }
            layout.items.RemoveAll(x => !keep.Contains(x.id));
            layout.RepairDefaultTabs();
        }

        bool PasteClipboard(string name, string raw)
        {
            if (string.IsNullOrEmpty(raw) || !raw.Contains("\"" + ClipboardKey + "\"")) return false;
            JObject root;
            ClipboardData data;
            try
            {
                root = ClipboardRoot(raw);
                if (root[ClipboardKey] is not JObject extra) return false;
                data = JsonUtility.FromJson<ClipboardData>(extra.ToString(Formatting.None));
            }
            catch (JsonException) { return false; }
            catch (ArgumentException) { return false; }
            if (data?.previews == null || data.hues == null ||
                data.previews.Any(x => x == null) || data.hues.Any(x => x == null || !float.IsFinite(x.shift)) ||
                data.layout?.items?.Any(x => x == null || string.IsNullOrEmpty(x.id)) == true) return false;
            var copy = CopyPasteGraph.FromJson(raw, Graph);
            if (copy == null || copy.IsEmpty()) return false;
            var nodes = copy.GetNodes<AbstractMaterialNode>().ToArray();
            var nodeIds = ClipboardIds(root, "m_Nodes");
            var noteIds = ClipboardIds(root, "m_StickyNotes");
            if (nodes.Length != nodeIds.Length || noteIds.Length != copy.stickyNotes.Count()) return false;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            graphObject.RegisterCompleteObjectUndo(name);
            try
            {
                if (data.layout?.Supported == true && copy.metaPropertyIds.Any() && !copy.inputs.Any())
                    ImportParameters(copy, data);
                int notesBefore = Graph.pastedStickyNotes.Count();
                editor.graphView.InsertCopyPasteGraph(copy);
                var notes = Graph.pastedStickyNotes.Skip(notesBefore).ToArray();
                Presentation metadata = null;
                foreach (var entry in data.previews)
                {
                    int i = Array.IndexOf(nodeIds, entry.nodeId);
                    if (i < 0 || Graph.GetNodeFromId(nodes[i].objectId) != nodes[i]) continue;
                    metadata ??= Presentation.GetOrCreate(Graph);
                    metadata.previews.Add(new Presentation.Entry { nodeId = nodes[i].objectId, settings = entry.settings });
                }
                foreach (var hue in data.hues)
                {
                    int i = Array.IndexOf(noteIds, hue.noteId);
                    if (i < 0 || i >= notes.Length) continue;
                    metadata ??= Presentation.GetOrCreate(Graph);
                    metadata.noteHues.Add(new Presentation.NoteHue { noteId = notes[i].objectId, shift = hue.shift });
                }
                metadata?.Dirty(ModificationScope.Layout);
                graphObject.isDirty = localEdit = true;
                nextUpdate = 0;
                Undo.CollapseUndoOperations(group);
                return true;
            }
            catch { Undo.RevertAllDownToGroup(group); throw; }
        }

        void ImportParameters(CopyPasteGraph copy, ClipboardData data)
        {
            var existing = WhimShaderParameterLayoutNode.Find(Graph);
            if (existing?.layout?.Supported == false) return;
            var imported = new Dictionary<string, string>();
            var properties = copy.metaProperties.ToArray();
            var ids = copy.metaPropertyIds.ToArray();
            if (ids.Length != properties.Length) return;
            var byProperty = copy.GetNodes<PropertyNode>().Where(x => x.property != null).ToLookup(x => x.property);
            for (int i = 0; i < properties.Length; ++i)
            {
                var property = properties[i];
                if (property == null || !byProperty.Contains(property) || !Graph.IsInputAllowedInGraph(property)) continue;
                var target = data.source == Graph.assetGuid
                    ? Graph.properties.FirstOrDefault(x => x.objectId == ids[i] && x.GetType() == property.GetType())
                    : null;
                if (target == null)
                {
                    target = WhimShaderParametersPanel.CopyProperty(Graph, property);
                    imported[ids[i]] = target.objectId;
                }
                foreach (var node in byProperty[property])
                {
                    node.owner = Graph;
                    node.property = target;
                }
            }
            if (imported.Count == 0) return;

            // Import each shared ancestor once. Remap the active Tab as well as
            // parent links, without merging unrelated groups with equal titles.
            var fragment = data.layout;
            KeepParameterPaths(fragment, imported.Keys.ToHashSet());
            var mapping = fragment.items.ToDictionary(x => x.id, _ => Guid.NewGuid().ToString("N"));
            string Remap(string id) => id != null && mapping.TryGetValue(id, out var mapped) ? mapped : string.Empty;
            foreach (var item in fragment.items)
            {
                item.id = Remap(item.id);
                item.parentId = Remap(item.parentId);
                item.defaultTabId = Remap(item.defaultTabId);
                if (item.kind == WhimShaderParameterItemKind.Parameter) item.propertyId = imported[item.propertyId];
            }
            var model = existing?.layout ?? WhimShaderParameterLayout.FromGraph(Graph);
            var addedIds = imported.Values.ToHashSet();
            model.items.RemoveAll(x => x.kind == WhimShaderParameterItemKind.Parameter && addedIds.Contains(x.propertyId));
            model.items.AddRange(fragment.items);
            model.Normalize(Graph);
            if (existing == null) Graph.AddNode(new WhimShaderParameterLayoutNode { layout = model });
            else { existing.layout = model; existing.Dirty(ModificationScope.Layout); }
        }
    }
}
