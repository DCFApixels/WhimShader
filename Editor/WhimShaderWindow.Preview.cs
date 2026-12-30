using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        WhimShaderPreviewService previewService;
        internal WhimShaderPreviewService PreviewService => previewService;

        internal void ClosePreviewValidationFixture()
        {
            hasUnsavedChanges = false;
            Close();
        }

        // After GraphEditorView and workspace/layout exist. This owns NodePresentation too.
        internal void InitializePreviews()
        {
            DisposePreviews();
            if (editor == null || Graph == null || layout == null) return;
            var viewport = rootVisualElement.Q("whimshader-body") ?? editor.parent;
            if (viewport == null) return;
            layout.Validate();
            previewService = new WhimShaderPreviewService(Graph, editor, viewport, layout,
                SaveWorkspace,
                () => { hasUnsavedChanges = true; nextUpdate = 0; Repaint(); }, diagnostics);
            previewService.SourceInvalidated = () => InvalidateSource();
            previewService.CustomPassAdded = CustomPassAdded;
            previewService.AutoPassChanged = () =>
            {
                if (nodeSettings != null) nodeSettings.StagesDirty = true;
                nextUpdate = 0;
            };
            previewService.OpenPreviewSettings = node => RevealNodeSettings(node, "node-preview-settings");
            previewService.validationGuard = validationGuard;
            previewService.SetPanelsHidden(workspace?.TemporarilyHidden == true);
            previewService.SetEdgeConnectorListener(new CatalogEdgeListener(this));
        }

        // After editor.HandleGraphChanges, BEFORE Graph.ClearChanges.
        internal void UpdatePreviews()
        {
            if (validationGuard?.Stopped == true) return;
            if (editor == null || Graph == null) { DisposePreviews(); return; }
            if (previewService == null || !ReferenceEquals(previewService.Graph, Graph) || !ReferenceEquals(previewService.Editor, editor))
                InitializePreviews();
            previewService?.Update(deferredValues);
        }

        // First in DisposeView, before native editor/workspace disposal and LUT release.
        internal void DisposePreviews()
        {
            nextEdit = nextNativeData = 0;
            deferredValues = false;
            held = null;
            previewService?.Dispose();
            previewService = null;
        }
    }
}
