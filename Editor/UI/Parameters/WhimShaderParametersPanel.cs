using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Drawing.Inspector.PropertyDrawers;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderParametersPanel : VisualElement, IDisposable
    {
        readonly GraphData graph;
        readonly MaterialGraphView graphView;
        readonly Action changed;
        readonly Action<AbstractShaderProperty> localEdit;
        readonly Action<AbstractShaderProperty, string, Action> editUniform;
        readonly ScrollView definitions = new(ScrollViewMode.Vertical);
        readonly ScrollView inspectorRoot = new(ScrollViewMode.Vertical);
        readonly VisualElement inspector = new();
        readonly Foldout selectedNodeInspector = new() { text = "Selected Node", value = true };
        readonly Dictionary<AbstractShaderProperty, List<Action>> refreshValues = new();
        readonly Dictionary<string, WhimShaderPropertyFields.Binding> propertyBindings = new();
        readonly Dictionary<string, Foldout> propertyBlocks = new();
        readonly Dictionary<string, VisualElement> inspectorFields = new();
        readonly Dictionary<string, bool> definitionExpanded = new();
        readonly Dictionary<string, bool> foldoutExpanded = new();
        readonly Dictionary<string, string> activeTabs = new();
        readonly List<IPropertyDrawer> nativeDrawers = new();
        readonly List<ShaderInput> renderedInputs = new();
        // Extensions opt in only after their ToConcreteNode implementation preserves their authored default.
        internal static Func<AbstractShaderProperty, bool> CanConvertExtensionToConcrete { get; set; }
        internal static bool CanConvertToValue(AbstractShaderProperty property) =>
            property != null && (property is not IShaderPropertyDrawer || CanConvertExtensionToConcrete?.Invoke(property) == true);
        WhimShaderParameterLayout layout;
        string signature, selectedId, layoutSignature;
        bool disposed, queued, rebuilding, rebuildFields;
        internal VisualElement Inspector => inspectorRoot;

        internal WhimShaderParametersPanel(GraphData graph, MaterialGraphView graphView, Action changed,
            Action<AbstractShaderProperty> localEdit, Action<AbstractShaderProperty, string, Action> editUniform)
        {
            this.graph = graph ?? throw new ArgumentNullException(nameof(graph));
            this.graphView = graphView ?? throw new ArgumentNullException(nameof(graphView));
            this.changed = changed ?? (() => { });
            this.localEdit = localEdit;
            this.editUniform = editUniform;
            name = "whimshader-parameters";
            AddToClassList("whimshader-parameters-panel");
            inspectorRoot.AddToClassList("whimshader-parameters-panel"); inspectorRoot.name = "whimshader-parameter-inspector";
            inspectorRoot.Add(inspector);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>("Packages/com.dcfapixels.whimshader/Editor/UI/Parameters/WhimShaderParameters.uss");
            if (sheet != null) { styleSheets.Add(sheet); inspectorRoot.styleSheets.Add(sheet); graphView.styleSheets.Add(sheet); }
            var toolbar = new UnityEditor.UIElements.Toolbar();
            toolbar.AddToClassList("whimshader-shader-graph-parameter-toolbar");
            var add = new ToolbarMenu { name = "graph-add-parameter" };
            add.AddToClassList("whimshader-layer-menu-button");
            add.AddToClassList("whimshader-shader-graph-parameter-add");
            add.EnableInClassList("whimshader-layer-menu-button--light", !EditorGUIUtility.isProSkin);
            add.Add(new LayerActionIcon(LayerActionIcon.Kind.Add));
            BuildAddMenu(add.menu); toolbar.Add(add);
            Add(toolbar); Add(definitions);
            definitions.AddToClassList("whimshader-parameter-scroll");
            graphView.RegisterCallback<DragUpdatedEvent>(GraphDragUpdated, TrickleDown.TrickleDown);
            graphView.RegisterCallback<DragPerformEvent>(GraphDragPerform, TrickleDown.TrickleDown);
            Refresh();
        }

        string Fingerprint()
        {
            var result = new StringBuilder();
            foreach (var input in AllInputs()) result.Append(input.Serialize());
            return result.Append(LayoutFingerprint()).ToString();
        }

        string LayoutFingerprint()
        {
            var result = new StringBuilder();
            var metadata = WhimShaderParameterLayoutNode.Find(graph);
            result.Append(metadata == null ? string.Empty : JsonUtility.ToJson(metadata.layout));
            if (metadata == null) foreach (var category in graph.categories)
            {
                result.Append(category.objectId).Append(category.name);
                foreach (var input in category.Children) result.Append(input.objectId);
            }
            return result.ToString();
        }

        bool HasEditingFocus()
        {
            var focused = panel?.focusController?.focusedElement as VisualElement;
            // Text/number drags retain focus; avoid replacing their element during an edit.
            return focused != null && (Contains(focused) || inspector.Contains(focused));
        }

        internal void Refresh()
        {
            if (disposed || rebuilding) return;
            using var timing = WhimShaderPerformance.MeasurePanel(graph, false);
            RefreshNodeHoverBindings();
            var current = AllInputs().ToList();
            bool replaced = current.Count != renderedInputs.Count;
            if (!replaced) for (int i = 0; i < current.Count; i++) if (!ReferenceEquals(current[i], renderedInputs[i])) { replaced = true; break; }
            string next = Fingerprint();
            if (!replaced && signature == next) { RefreshValues(); return; }
            if (!replaced && HasEditingFocus()) { RefreshValues(); return; }
            Rebuild(current, next);
        }

        // WhimTex RefreshInterface separates values and panel layout. Here the
        // restored model has new ShaderInput instances even for unchanged fields.
        internal void Restore()
        {
            if (disposed || rebuilding) return;
            var inputs = AllInputs().ToList();
            if (!CanRetain()) { Refresh(); return; }
            RefreshNodeHoverBindings();
            for (int i = 0; i < inputs.Count; i++)
            {
                var previous = (AbstractShaderProperty)renderedInputs[i];
                var next = (AbstractShaderProperty)inputs[i];
                renderedInputs[i] = next;
                propertyBindings[next.objectId].Current = next;
                if (refreshValues.Remove(previous, out var fields))
                {
                    refreshValues[next] = fields;
                    if (previous.Serialize() != next.Serialize()) RefreshValues(next);
                }
            }
            signature = Fingerprint();

            bool CanRetain()
            {
                if (queued || rebuildFields || nativeDrawers.Count != 0 || layout?.Supported != true ||
                    inputs.Count != renderedInputs.Count || HasEditingFocus()) return false;
                for (int i = 0; i < inputs.Count; i++)
                {
                    if (inputs[i] is not AbstractShaderProperty next || renderedInputs[i] is not AbstractShaderProperty old ||
                        old.objectId != next.objectId || !propertyBindings.TryGetValue(next.objectId, out var binding) ||
                        !binding.Compatible(next)) return false;
                }
                // FromGraph assigns new UI ids on each call. Compare the source
                // categories and property ids instead of those temporary ids.
                return LayoutFingerprint() == layoutSignature;
            }
        }

        internal int Rebuilds { get; private set; }

        void Rebuild(List<ShaderInput> inputs, string next, bool layoutOnly = false)
        {
            Rebuilds++;
            rebuilding = true;
            try
            {
                var model = WhimShaderParameterLayoutNode.Find(graph)?.layout?.Copy() ?? WhimShaderParameterLayout.FromGraph(graph);
                model.Normalize(graph);
                // Group edits leave property instances and their control contracts intact.
                // Never retain native drawers across replacement, undo or input changes.
                bool retain = layoutOnly && model.Supported && layout?.Supported == true &&
                    !graph.keywords.Any() && !graph.dropdowns.Any() && inputs.SequenceEqual(renderedInputs) &&
                    model.items.Where(i => i.kind == WhimShaderParameterItemKind.Parameter)
                        .All(i => propertyBlocks.ContainsKey(i.id) && layout.Find(i.id)?.propertyId == i.propertyId);
                if (!retain)
                {
                    DisposeDrawers(); refreshValues.Clear(); propertyBindings.Clear(); propertyBlocks.Clear(); inspectorFields.Clear();
                }
                definitions.Clear(); inspector.Clear();
                layout = model;
                layoutSignature = LayoutFingerprint();
                renderedInputs.Clear(); renderedInputs.AddRange(inputs);
                signature = next;
                if (!layout.Supported)
                {
                    var message = "This parameter layout uses an unsupported format version. Editing is disabled.";
                    definitions.Add(new HelpBox(message, HelpBoxMessageType.Error));
                    inspector.Add(new HelpBox(message, HelpBoxMessageType.Error));
                    return;
                }
                BuildDefinitions(); BuildNativeInputDefinitions(); BuildInspector();
                definitions.SetEnabled(graph.owner != null); inspector.SetEnabled(graph.owner != null);
            }
            finally { rebuilding = false; }
        }

        void RefreshValues(AbstractShaderProperty property = null)
        {
            if (property != null)
            {
                if (refreshValues.TryGetValue(property, out var fields))
                    foreach (var refresh in fields) refresh();
                return;
            }
            foreach (var fields in refreshValues.Values)
                foreach (var refresh in fields) refresh();
        }
        void QueueRebuild()
        {
            rebuildFields = true;
            QueueLayout();
        }

        void QueueLayout()
        {
            if (disposed || queued) return;
            queued = true;
            schedule.Execute(() =>
            {
                queued = false;
                if (disposed) return;
                using var timing = WhimShaderPerformance.MeasurePanel(graph, false);
                bool retain = !rebuildFields;
                rebuildFields = false;
                Rebuild(AllInputs().ToList(), Fingerprint(), retain);
            });
        }

        AbstractShaderProperty Property(string id) => graph.properties.FirstOrDefault(p => p.objectId == id);

        WhimShaderParameterLayout WritableLayout()
        {
            var node = WhimShaderParameterLayoutNode.Find(graph);
            if (node == null)
            {
                // Retain the IDs shown before the first edit, so the first move/rename resolves its target.
                node = new WhimShaderParameterLayoutNode { layout = layout?.Copy() ?? WhimShaderParameterLayout.FromGraph(graph) };
                graph.AddNode(node);
            }
            node.layout ??= layout?.Copy() ?? WhimShaderParameterLayout.FromGraph(graph);
            if (!node.layout.Supported) throw new InvalidOperationException("Unsupported parameter layout version.");
            node.layout.Normalize(graph);
            return node.layout;
        }

        void EditLayout(string label, Action<WhimShaderParameterLayout> edit)
        {
            if (disposed || graph.owner == null || layout?.Supported == false) return;
            graph.owner.RegisterCompleteObjectUndo(label);
            var model = WritableLayout(); edit(model); model.Normalize(graph);
            WhimShaderParameterLayoutNode.Find(graph).Dirty(ModificationScope.Layout);
            localEdit(null); QueueLayout();
        }

        // Reference, name, exposure and compile-time options still require validation.
        void EditDefinition(AbstractShaderProperty property, string label, Action edit)
        {
            if (disposed || graph.owner == null || !ReferenceEquals(Property(property.objectId), property)) return;
            graph.owner.RegisterCompleteObjectUndo(label); edit();
            NotifyProperty(property, ModificationScope.Graph);
            signature = Fingerprint(); RefreshValues(); changed();
        }

        void EditValue(AbstractShaderProperty property, string label, Action edit)
        {
            if (!WhimShaderPreviewProperties.IsUniform(property))
            {
                EditDefinition(property, label, edit);
                return;
            }
            if (disposed || graph.owner == null || !ReferenceEquals(Property(property.objectId), property)) return;
            if (WhimShaderPreviewHistory.Numeric(property) && WhimShaderPropertyFields.UsesBuiltInFields)
                editUniform(property, label, edit);
            else
            {
                graph.owner.RegisterCompleteObjectUndo(label);
                edit();
            }
            ValueChanged(property);
        }

        internal void ValueChanged(AbstractShaderProperty property)
        {
            // Some native consumers (e.g. Switch) can escalate a value edit to a topology edit.
            // Honour their notification, and cover property nodes not registered as observers.
            var observers = property.InputObservers.ToArray();
            foreach (var observer in observers) observer.OnShaderInputUpdated(ModificationScope.Node);
            foreach (var node in graph.GetNodes<PropertyNode>())
                if (node.property == property && !observers.Contains(node)) node.Dirty(ModificationScope.Node);
            localEdit(property);
            RefreshValues(property);
        }

        void NotifyProperty(AbstractShaderProperty property, ModificationScope scope)
        {
            foreach (var observer in property.InputObservers.ToArray()) observer.OnShaderInputUpdated(scope);
            foreach (var node in graph.GetNodes<PropertyNode>().Where(n => n.property == property))
            { node.UpdateNodeDisplayName(property.displayName); node.Dirty(scope); }
            foreach (var node in graph.GetNodes<SubGraphNode>()) { node.ValidateNode(); node.Dirty(scope); }
            graph.ValidateGraph();
            if (graph.owner != null) graph.owner.isDirty = true;
        }

        VisualElement NativeSettings(ShaderInput property)
        {
            var drawer = new ShaderInputPropertyDrawer(); nativeDrawers.Add(drawer);
            drawer.inspectorUpdateDelegate = QueueRebuild;
            var model = new ShaderInputViewModel
            {
                model = property, parentView = this, isSubGraph = graph.isSubGraph,
                isInputExposed = graph.isSubGraph || property.isExposed,
                inputName = property.displayName, inputTypeName = InputTypeName(property),
                requestModelChangeAction = action => graph.owner.graphDataStore.Dispatch(action)
            };
            drawer.GetViewModel(model, graph, (refresh, scope) =>
            {
                NotifyInput(property, scope); changed();
                if (refresh) QueueRebuild();
                else { signature = Fingerprint(); RefreshValues(); }
            });
            var content = drawer.DrawProperty(null, property, null);
            content.AddToClassList("whimshader-parameter-native-settings");
            return content;
        }

        WhimShaderPropertyFields.Binding BindingFor(AbstractShaderProperty property)
        {
            if (!propertyBindings.TryGetValue(property.objectId, out var binding))
                propertyBindings.Add(property.objectId, binding = new WhimShaderPropertyFields.Binding(property));
            return binding;
        }

        VisualElement ValueField(AbstractShaderProperty property, string label)
        {
            if (!refreshValues.TryGetValue(property, out var fields))
                refreshValues.Add(property, fields = new List<Action>());
            if (property is IShaderPropertyDrawer extension)
            {
                // Native extensions (including LUT properties) take priority over their Texture2D base class.
                var root = new VisualElement();
                if (!string.IsNullOrEmpty(label) && label != "Default") root.Add(new Label(label));
                var content = new VisualElement(); root.Add(content);
                string previous = null;
                void Sync()
                {
                    string next = property.Serialize();
                    var focused = content.panel?.focusController?.focusedElement as VisualElement;
                    if (previous == next || focused != null && content.Contains(focused)) return;
                    previous = next; content.Clear(); var sheet = new PropertySheet(); content.Add(sheet);
                    extension.HandlePropertyField(sheet, undo => graph.owner.RegisterCompleteObjectUndo(undo), (rebuild, scope) =>
                    {
                        if (!rebuild && scope == ModificationScope.Node && property is WhimLutShaderProperty)
                        {
                            previous = property.Serialize();
                            ValueChanged(property);
                            return;
                        }
                        NotifyProperty(property, scope); changed();
                        if (rebuild) QueueRebuild();
                        else { previous = property.Serialize(); signature = Fingerprint(); RefreshValues(); }
                    });
                }
                Sync(); fields.Add(Sync); return root;
            }
            var target = BindingFor(property);
            return WhimShaderPropertyFields.Create(target, label, (undo, edit) => EditValue(target.Current, undo, edit), fields) ?? NativeSettings(property);
        }

        void BuildAddMenu(DropdownMenu menu)
        {
            var catalog = graphView.GetFirstAncestorOfType<GraphEditorView>()?.blackboardController?.ViewModel.propertyNameToAddActionMap;
            if (catalog != null) foreach (var entry in catalog)
            {
                if (entry.Value is not AddShaderInputAction) continue;
                string key = entry.Key;
                menu.AppendAction("Parameter/" + key, _ =>
                {
                    var current = graphView.GetFirstAncestorOfType<GraphEditorView>()?.blackboardController?.ViewModel.propertyNameToAddActionMap;
                    if (current != null && current.TryGetValue(key, out var action) && action is AddShaderInputAction add) AddProperty(add);
                }, _ => CanEdit ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            }
            else AddFallbackPropertyMenu(menu);
            if (catalog != null) AddNativeInputMenu(menu);
            foreach (var kind in new[] { WhimShaderParameterItemKind.Group, WhimShaderParameterItemKind.Foldout, WhimShaderParameterItemKind.Tabs, WhimShaderParameterItemKind.Tab })
            {
                var retained = kind;
                menu.AppendAction(kind.ToString(), _ => AddGroup(retained), _ => CanEdit &&
                    (retained != WhimShaderParameterItemKind.Tab || layout?.Find(selectedId)?.kind == WhimShaderParameterItemKind.Tabs)
                    ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            }
        }

        bool CanEdit => !disposed && graph.owner != null && layout?.Supported != false;
        string InsertionParent(WhimShaderParameterItemKind kind)
        {
            var selected = layout?.Find(selectedId);
            string parent = selected != null && layout.CanParent(kind, selected.id) ? selected.id : selected?.parentId;
            return layout != null && layout.CanParent(kind, parent) ? parent : string.Empty;
        }

        internal bool CanCreateParameter(AbstractShaderProperty property) =>
            CanEdit && property != null && graph.IsInputAllowedInGraph(property);

        internal void AddProperty(AddShaderInputAction action, Action<AbstractShaderProperty> connect = null)
        {
            if (!CanEdit) return;
            string parent = InsertionParent(WhimShaderParameterItemKind.Parameter);
            // Native creation dispatch keeps the native blackboard's observers in sync.
            Undo.IncrementCurrentGroup(); int undo = Undo.GetCurrentGroup();
            graph.owner.RegisterCompleteObjectUndo("Add Shader Parameter");
            if (!graph.categories.Any()) graph.AddCategory(CategoryData.DefaultCategory());
            graph.owner.graphDataStore.Dispatch(action);
            if (action.shaderInputReference is AbstractShaderProperty property)
            {
                var model = WritableLayout();
                var item = model.items.First(x => x.propertyId == property.objectId);
                if (model.CanParent(item.kind, parent)) model.Move(item.id, parent);
                selectedId = item.id; definitionExpanded[item.id] = true;
                connect?.Invoke(property);
                NotifyProperty(property, ModificationScope.Graph);
            }
            else if (action.shaderInputReference is ShaderInput input)
            {
                selectedId = NativeInputId(input); definitionExpanded[selectedId] = true;
                NotifyInput(input, ModificationScope.Topological);
            }
            Undo.CollapseUndoOperations(undo); changed(); QueueRebuild();
        }

        internal void AddGroup(WhimShaderParameterItemKind kind)
        {
            string parent = InsertionParent(kind);
            if (!CanEdit || !layout.CanParent(kind, parent)) return;
            EditLayout("Add Parameter Group", model =>
            {
                var group = model.Add(kind, parent, kind.ToString()); selectedId = group.id;
                if (kind == WhimShaderParameterItemKind.Tabs)
                { var tab = model.Add(WhimShaderParameterItemKind.Tab, group.id, "Tab 1"); group.defaultTabId = tab.id; }
            });
        }

        // Also used for imported parameter nodes. Keep SG's category, reference
        // sanitization, per-type copy hooks and blackboard notifications.
        internal static AbstractShaderProperty CopyProperty(GraphData graph, AbstractShaderProperty source)
        {
            if (!graph.categories.Any()) graph.AddCategory(CategoryData.DefaultCategory());
            var action = new CopyShaderInputAction { shaderInputToCopy = source };
            graph.owner.graphDataStore.Dispatch(action);
            var copy = action.copiedShaderInput as AbstractShaderProperty;
            if (copy == null) throw new InvalidOperationException("Cannot copy " + source.displayName);
            // Native Copy omits these settings, and several property types
            // initially share mutable backing data with the source.
            copy.PerRendererData = source.PerRendererData;
            copy.customSlotLabel = source.customSlotLabel;
            switch (copy)
            {
                case Vector1ShaderProperty number when source is Vector1ShaderProperty original:
                    number.cSharpEnumType = original.cSharpEnumType;
                    number.enumNames = original.enumNames.ToList();
                    number.enumValues = original.enumValues.ToList();
                    break;
                case GradientShaderProperty gradient:
                    gradient.value = new Gradient { mode = gradient.value.mode, colorSpace = gradient.value.colorSpace,
                        colorKeys = gradient.value.colorKeys, alphaKeys = gradient.value.alphaKeys };
                    break;
                case WhimLutShaderProperty: break; // Its copy hook owns the independent LUT.
                case Texture2DShaderProperty texture:
                    texture.value = new SerializableTexture { texture = texture.value.texture }; break;
                case Texture3DShaderProperty volume:
                    volume.value = new SerializableTexture { texture = volume.value.texture }; break;
                case Texture2DArrayShaderProperty array:
                    array.value = new SerializableTextureArray { textureArray = array.value.textureArray }; break;
                case CubemapShaderProperty cube:
                    cube.value = new SerializableCubemap { cubemap = cube.value.cubemap }; break;
            }
            return copy;
        }

        // WhimTex ShaderGraphWindow.Parameters.DuplicateParameter keeps the
        // duplicate directly after the original, even inside a nested tab.
        internal AbstractShaderProperty DuplicateParameter(string id)
        {
            if (!CanEdit || Property(id) is not { } source) return null;
            Undo.IncrementCurrentGroup();
            int undo = Undo.GetCurrentGroup();
            graph.owner.RegisterCompleteObjectUndo("Duplicate Shader Parameter");
            try
            {
                var model = WritableLayout();
                var original = model.items.Single(x => x.propertyId == id);
                var next = model.Children(original.parentId).SkipWhile(x => x != original).Skip(1).FirstOrDefault();
                string name = source.displayName + " Copy";
                var copy = CopyProperty(graph, source);
                string unique = name;
                for (int i = 2; graph.properties.Any(x => x != copy && x.displayName == unique); i++) unique = name + " " + i;
                copy.SetDisplayNameAndSanitizeForGraph(graph, unique);
                var item = model.AddProperty(copy, original.parentId);
                model.Move(item.id, original.parentId, next?.id);
                selectedId = item.id; definitionExpanded[item.id] = true;
                NotifyProperty(copy, ModificationScope.Graph);
                changed(); QueueRebuild();
                Undo.CollapseUndoOperations(undo);
                return copy;
            }
            catch { Undo.RevertAllDownToGroup(undo); throw; }
        }

        void DeleteProperty(string id)
        {
            var property = Property(id); if (!CanEdit || property == null) return;
            var usages = graph.GetNodes<PropertyNode>().Where(n => n.property == property).ToList();
            if (usages.Count > 0 && !CanConvertToValue(property))
            {
                EditorUtility.DisplayDialog("Cannot Delete Parameter", "This custom parameter has not registered a lossless concrete-node conversion. Disconnect or replace its usages before deleting it.", "OK");
                return;
            }
            foreach (var usage in usages)
            {
                var concrete = property.ToConcreteNode();
                bool supported = concrete != null && concrete.GetOutputSlots<MaterialSlot>().Any(s => s.valueType == usage.FindOutputSlot<MaterialSlot>(PropertyNode.OutputSlotId)?.valueType);
                concrete?.Dispose();
                if (!supported)
                {
                    EditorUtility.DisplayDialog("Cannot Delete Parameter", "This parameter is in use and has no compatible concrete node. Disconnect or replace its usages before deleting it.", "OK");
                    return;
                }
            }
            if (usages.Count > 0 && !EditorUtility.DisplayDialog("Delete Used Parameter",
                $"Delete '{property.displayName}'? Its {usages.Count} property node(s) will become concrete nodes using the current default value. Connections will be preserved.", "Convert and Delete", "Cancel")) return;
            graph.owner.RegisterCompleteObjectUndo("Delete Shader Parameter");
            graph.owner.graphDataStore.Dispatch(new DeleteShaderInputAction { shaderInputsToDelete = new List<ShaderInput> { property } });
            WritableLayout().Normalize(graph);
            changed(); QueueRebuild();
        }

        void DisposeDrawers() { foreach (var drawer in nativeDrawers) drawer.DisposePropertyDrawer(); nativeDrawers.Clear(); }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; DisposeDrawers(); DisposeNodeHoverBindings();
            graphView.UnregisterCallback<DragUpdatedEvent>(GraphDragUpdated, TrickleDown.TrickleDown);
            graphView.UnregisterCallback<DragPerformEvent>(GraphDragPerform, TrickleDown.TrickleDown);
        }
    }
}
