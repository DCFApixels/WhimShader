using System;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderImportWindow : EditorWindow
    {
        const string Command = "Assets/Convert to WhimShader";
        [SerializeField] string sourcePath;
        [SerializeField] Material sourceMaterial;
        [SerializeField] WhimShaderLabImport.ImportMode mode;
        string materialSnapshot;
        string original;
        WhimShaderLabImport.Report report;
        WhimShaderImportComparison comparison;

        void OnDisable() => ClearComparison();

        void ClearComparison()
        {
            comparison?.Dispose();
            comparison = null;
        }

        static string SelectedShaderPath() => AssetDatabase.GetAssetPath(
            Selection.activeObject is Material material ? material.shader : Selection.activeObject);

        [MenuItem(Command, true)]
        static bool CanImport() => Selection.objects.Length == 1 &&
            SelectedShaderPath().EndsWith(".shader", StringComparison.OrdinalIgnoreCase);

        [MenuItem(Command, false, 205)]
        static void Import()
        {
            var window = CreateInstance<WhimShaderImportWindow>();
            window.sourcePath = SelectedShaderPath();
            window.sourceMaterial = Selection.activeObject as Material;
            window.titleContent = new GUIContent("WhimShader Import");
            window.minSize = new Vector2(340, 240);
            window.position = new Rect(window.position.position, new Vector2(800, 600));
            window.ShowUtility();
        }

        string Read()
        {
            string file = WhimShaderFunctions.PhysicalPath(sourcePath);
            if (new FileInfo(file).Length > 1048576) throw new FormatException("Select a smaller shader.");
            return File.ReadAllText(file);
        }

        string Snapshot() => sourceMaterial != null ? EditorJsonUtility.ToJson(sourceMaterial) : null;

        bool NeedsReview() => Snapshot() != materialSnapshot || Read() != original || !WhimShaderLabImport.DependenciesMatch(report);

        void CreateGUI()
        {
            ClearComparison();
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = 10;
            root.style.paddingTop = root.style.paddingBottom = 8;
            try
            {
                materialSnapshot = Snapshot();
                if (sourceMaterial != null && sourceMaterial.shader != AssetDatabase.LoadAssetAtPath<Shader>(sourcePath))
                    throw new FormatException("Select a material using the source shader.");
                report = WhimShaderLabImport.Convert(original = Read(), sourcePath: sourcePath, mode: mode, material: sourceMaterial);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            { report = new WhimShaderLabImport.Report { error = e.Message }; }

            root.Add(new Label(sourcePath) { tooltip = sourcePath, enableRichText = false,
                style = { whiteSpace = WhiteSpace.Normal, unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 6 } });
            var options = new EnumField("Mode", mode)
            {
                tooltip = "Preserve Keywords creates editable switches. Bake Variant keeps just the selected combination."
            };
            options.RegisterValueChangedCallback(e => { mode = (WhimShaderLabImport.ImportMode)e.newValue; CreateGUI(); });
            root.Add(options);
            var material = new ObjectField("Material") { objectType = typeof(Material), allowSceneObjects = false,
                tooltip = "Select the keyword variant and render states. Leave empty for shader defaults.", value = sourceMaterial };
            material.RegisterValueChangedCallback(e => { sourceMaterial = e.newValue as Material; CreateGUI(); });
            root.Add(material);
            var content = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1, flexShrink = 1 } };
            if (report.Ready) AddComparison(content);
            content.Add(new Label(report.Summary()) { enableRichText = false,
                style = { whiteSpace = WhiteSpace.Normal } });
            root.Add(content);
            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 8, flexShrink = 0 } };
            actions.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = sourcePath + "\n" + report.Summary() +
                (comparison == null ? "" : "\n\nComparison\n" + comparison.Summary)) { text = "Copy Report" });
            actions.Add(new VisualElement { style = { flexGrow = 1 } });
            actions.Add(new Button(Close) { text = "Cancel" });
            var save = new Button(Save) { text = "Create Graph" };
            save.SetEnabled(report.Ready);
            actions.Add(save);
            root.Add(actions);
        }

        void AddComparison(ScrollView content)
        {
            var toolbar = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var status = new Label { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, marginBottom = 6 } };
            void Reset()
            {
                row.Clear();
                ClearComparison();
                status.text = "Compare the forward pass with defaults or a source material before creating the graph.";
            }
            Reset();
            toolbar.Add(new Button(() =>
            {
                Reset();
                try
                {
                    if (NeedsReview())
                    {
                        CreateGUI();
                        ShowNotification(new GUIContent("Import inputs changed. Review the updated report."));
                        return;
                    }
                    var shader = AssetDatabase.LoadAssetAtPath<Shader>(sourcePath);
                    comparison = WhimShaderImportComparison.Render(report, shader, sourceMaterial);
                    var labels = new[] { "Original", "Converted", "Difference ×" + WhimShaderImportComparison.Gain };
                    for (int i = 0; i < labels.Length; i++)
                    {
                        var cell = new VisualElement { style = { flexGrow = 1, flexBasis = 0, minWidth = 0,
                            marginLeft = 2, marginRight = 2 } };
                        cell.Add(new Label(labels[i]) { style = { unityTextAlign = TextAnchor.MiddleCenter,
                            unityFontStyleAndWeight = FontStyle.Bold, marginTop = 5, marginBottom = 3 } });
                        var image = new Image { image = comparison.images[i], scaleMode = ScaleMode.ScaleToFit,
                            style = { width = Length.Percent(100), alignSelf = Align.Center, maxWidth = WhimShaderImportComparison.Size } };
                        cell.RegisterCallback<GeometryChangedEvent>(e =>
                        {
                            if (e.newRect.width != e.oldRect.width)
                                image.style.height = Mathf.Min(e.newRect.width, WhimShaderImportComparison.Size);
                        });
                        cell.Add(image);
                        row.Add(cell);
                    }
                    status.text = comparison.Summary;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Reset();
                    status.text = "Comparison unavailable. " + ex.Message;
                }
            }) { text = "Compare" });
            content.Add(toolbar);
            content.Add(row);
            content.Add(status);
        }

        void Save()
        {
            string folder = sourcePath.StartsWith("Assets/", StringComparison.Ordinal)
                ? Path.GetDirectoryName(sourcePath).Replace('\\', '/') : "Assets";
            string proposed = AssetDatabase.GenerateUniqueAssetPath(folder + "/" +
                Path.GetFileNameWithoutExtension(sourcePath) + ".whimshader");
            string path = EditorUtility.SaveFilePanelInProject("Create WhimShader graph",
                Path.GetFileNameWithoutExtension(proposed), "whimshader", "Choose a new graph file.", folder);
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (!path.EndsWith(".whimshader", StringComparison.OrdinalIgnoreCase) || File.Exists(path))
                    throw new IOException("Choose a new .whimshader path. Existing assets are never overwritten.");
                if (NeedsReview())
                {
                    CreateGUI();
                    ShowNotification(new GUIContent("Import inputs changed. Review the updated report."));
                    return;
                }
                WhimShaderWindow.WriteAtomic(path, report.json, createOnly: true);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                WhimShaderWindow.Open(path);
                Close();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            { EditorUtility.DisplayDialog("WhimShader import", e.Message, "OK"); }
        }
    }
}
