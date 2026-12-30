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
        string original;
        WhimShaderLabImport.Report report;
        WhimShaderImportComparison comparison;

        void OnDisable() => ClearComparison();

        void ClearComparison()
        {
            comparison?.Dispose();
            comparison = null;
        }

        [MenuItem(Command, true)]
        static bool CanImport() => Selection.objects.Length == 1 &&
            AssetDatabase.GetAssetPath(Selection.activeObject).EndsWith(".shader", StringComparison.OrdinalIgnoreCase);

        [MenuItem(Command, false, 205)]
        static void Import()
        {
            var window = CreateInstance<WhimShaderImportWindow>();
            window.sourcePath = AssetDatabase.GetAssetPath(Selection.activeObject);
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

        void CreateGUI()
        {
            ClearComparison();
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = 10;
            root.style.paddingTop = root.style.paddingBottom = 8;
            try { report = WhimShaderLabImport.Convert(original = Read(), sourcePath: sourcePath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            { report = new WhimShaderLabImport.Report { error = e.Message }; }

            root.Add(new Label(sourcePath) { tooltip = sourcePath, enableRichText = false,
                style = { whiteSpace = WhiteSpace.Normal, unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 6 } });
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
            var material = new ObjectField("Material") { objectType = typeof(Material), allowSceneObjects = false,
                tooltip = "Optional. Leave empty to compare shader defaults.", style = { flexGrow = 1, minWidth = 0 } };
            material.labelElement.style.minWidth = 0;
            material.labelElement.style.width = StyleKeyword.Auto;
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var status = new Label { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, marginBottom = 6 } };
            void Reset()
            {
                row.Clear();
                ClearComparison();
                status.text = "Compare the forward pass with defaults or a source material before creating the graph.";
            }
            Reset();
            material.RegisterValueChangedCallback(_ => Reset());
            toolbar.Add(material);
            toolbar.Add(new Button(() =>
            {
                Reset();
                try
                {
                    if (Read() != original || !WhimShaderLabImport.DependenciesMatch(report))
                    {
                        CreateGUI();
                        ShowNotification(new GUIContent("Shader or include changed. Review the updated report."));
                        return;
                    }
                    var shader = AssetDatabase.LoadAssetAtPath<Shader>(sourcePath);
                    comparison = WhimShaderImportComparison.Render(report, shader, material.value as Material);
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
                if (Read() != original || !WhimShaderLabImport.DependenciesMatch(report))
                {
                    CreateGUI();
                    ShowNotification(new GUIContent("Shader or include changed. Review the updated report."));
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
