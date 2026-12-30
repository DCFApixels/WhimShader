using System;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Mode = DCFApixels.WhimShader.WhimShaderLabImport.ImportMode;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderImportWindow : EditorWindow
    {
        const string Command = "Assets/Convert to WhimShader";
        [SerializeField] string sourcePath;
        [SerializeField] Material sourceMaterial;
        Hash128 sourceDependencies;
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
        static bool CanImport()
        {
            if (Selection.objects.Length != 1) return false;
            string path = SelectedShaderPath();
            return path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) || WhimShaderLabImport.IsShaderGraph(path);
        }

        [MenuItem(Command, false, 205)]
        static void Import()
        {
            var window = CreateInstance<WhimShaderImportWindow>();
            window.sourcePath = SelectedShaderPath();
            window.sourceMaterial = Selection.activeObject as Material;
            window.titleContent = new GUIContent("Convert to WhimShader");
            window.minSize = new Vector2(340, 240);
            window.position = new Rect(window.position.position, new Vector2(800, 600));
            window.ShowUtility();
        }

        string Read()
        {
            string file = WhimShaderFunctions.PhysicalPath(sourcePath);
            if (!WhimShaderLabImport.IsShaderGraph(sourcePath) && new FileInfo(file).Length > 1048576)
                throw new FormatException("Select a smaller shader.");
            return File.ReadAllText(file);
        }

        string Snapshot() => sourceMaterial != null ? EditorJsonUtility.ToJson(sourceMaterial) : null;

        bool NeedsReview(Func<string> read) => Snapshot() != materialSnapshot || read() != original ||
            report.nativeGraph && AssetDatabase.GetAssetDependencyHash(sourcePath) != sourceDependencies ||
            !WhimShaderLabImport.DependenciesMatch(report);

        void CreateGUI()
        {
            if (!string.IsNullOrEmpty(sourcePath))
                Review(sourcePath, sourceMaterial, Read, () => AssetDatabase.LoadAssetAtPath<Shader>(sourcePath));
        }

        internal void Review(string path, Material material, Func<string> read, Func<Shader> shader, Action checkpoint = null)
        {
            sourcePath = path;
            sourceMaterial = material;
            ClearComparison();
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = 10;
            root.style.paddingTop = root.style.paddingBottom = 8;
            try
            {
                materialSnapshot = Snapshot();
                if (WhimShaderLabImport.IsShaderGraph(path)) sourceDependencies = AssetDatabase.GetAssetDependencyHash(path);
                if (sourceMaterial != null && sourceMaterial.shader != shader())
                    throw new FormatException("Select a material using the source shader.");
                report = WhimShaderLabImport.Convert(original = read(), checkpoint, sourcePath, mode: mode, material: sourceMaterial);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            { report = new WhimShaderLabImport.Report { error = e.Message }; }

            root.Add(new Label(sourcePath) { tooltip = sourcePath, enableRichText = false,
                style = { whiteSpace = WhiteSpace.Normal, unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 6 } });
            void Reload(Mode next, Material selected)
            {
                mode = next;
                Review(path, selected, read, shader, checkpoint);
            }

            var field = new ObjectField("Material") { name = "source-material", objectType = typeof(Material),
                allowSceneObjects = false, value = sourceMaterial,
                tooltip = report.nativeGraph ? "Use this material for comparison. The new graph keeps the original graph defaults." :
                    "Select the keyword variant and render states. Leave empty for shader defaults." };
            field.RegisterValueChangedCallback(e => Reload(mode, e.newValue as Material));
            root.Add(field);
            if (report.hasKeywordOptions)
            {
                var options = new EnumField("Mode", mode) { name = "import-mode",
                    tooltip = "Preserve Keywords keeps editable variants and material bindings. Bake Variant fixes both to the selected values." };
                options.RegisterValueChangedCallback(e => Reload((Mode)e.newValue, sourceMaterial));
                root.Add(options);
            }
            else if (report.hasStateOptions)
            {
                // Bake also freezes render-state properties on shaders with no keyword variants.
                var bindings = new Toggle("Keep State Bindings") { name = "keep-bindings", value = mode == Mode.PreserveKeywords,
                    tooltip = "Keep material controls for render states. Turn off to use fixed values." };
                bindings.RegisterValueChangedCallback(e => Reload(e.newValue ? Mode.PreserveKeywords : Mode.BakeVariant, sourceMaterial));
                root.Add(bindings);
            }

            var content = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1, flexShrink = 1 } };
            root.Add(content);
            if (report.Ready)
            {
                AddComparison(content, () =>
                {
                    if (NeedsReview(read))
                    {
                        Reload(mode, sourceMaterial);
                        ShowNotification(new GUIContent("Inputs changed. Review the updated report."));
                        return null;
                    }
                    return WhimShaderImportComparison.Render(report, shader(), sourceMaterial, checkpoint);
                });
                string Count(int n, string noun) => n + " " + noun + (n == 1 ? "" : "s");
                var ready = Text("Ready to convert", "import-ready");
                ready.style.unityFontStyleAndWeight = FontStyle.Bold;
                content.Add(ready);
                content.Add(Text(Count(report.nodeCount, "node") + "  ·  " + Count(report.parameterCount, "parameter") +
                    "  ·  " + Count(report.keywordCount, "keyword"), "import-counts"));
            }
            else
            {
                var error = new HelpBox(report.error, HelpBoxMessageType.Error) { name = "import-error" };
                content.Add(error);
                if (report.suggestBake)
                    content.Add(new Button(() => Reload(Mode.BakeVariant, sourceMaterial))
                        { name = "bake-variant", text = "Bake Variant", style = { alignSelf = Align.FlexStart } });
            }

            if (report.review.Count > 0)
            {
                var warnings = new Foldout { text = $"Warnings ({report.review.Count})", name = "import-warnings", value = false };
                foreach (string note in report.review) warnings.Add(Text("• " + note));
                content.Add(warnings);
            }
            var details = new Foldout { text = "Conversion Report", name = "import-details", value = !report.Ready };
            details.Add(Text(report.Details()));
            details.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = sourcePath + "\n" + report.Summary() +
                (comparison == null ? "" : "\n\nComparison\n" + comparison.Summary))
                { text = "Copy Report", style = { alignSelf = Align.FlexStart } });
            content.Add(details);

            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.FlexEnd,
                marginTop = 8, flexShrink = 0 } };
            actions.Add(new Button(Close) { text = "Cancel" });
            var save = new Button(Save) { text = "Create Graph", name = "create-graph" };
            save.SetEnabled(report.Ready);
            actions.Add(save);
            root.Add(actions);
        }

        static Label Text(string text, string name = null) => new(text)
        {
            name = name, enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, minWidth = 0 }
        };

        void AddComparison(VisualElement content, Func<WhimShaderImportComparison> render)
        {
            var preview = new Box();
            content.Add(preview);
            var row = new VisualElement { name = "import-comparison", style = {
                flexDirection = FlexDirection.Row, display = DisplayStyle.None } };
            var status = Text("Compare the original and converted forward passes on the same sphere.");
            status.style.unityTextAlign = TextAnchor.MiddleCenter;
            var images = new Image[3];
            var labels = new[] { "Original", "Converted", "Difference ×" + WhimShaderImportComparison.Gain };
            for (int i = 0; i < labels.Length; i++)
            {
                var cell = new VisualElement { style = { flexGrow = 1, flexBasis = 0, minWidth = 0 } };
                var title = Text(labels[i]);
                title.style.unityTextAlign = TextAnchor.MiddleCenter;
                title.style.unityFontStyleAndWeight = FontStyle.Bold;
                cell.Add(title);
                var image = images[i] = new Image { scaleMode = ScaleMode.ScaleToFit, style = {
                    width = Length.Percent(100), alignSelf = Align.Center, maxWidth = WhimShaderImportComparison.Size,
                    display = DisplayStyle.None } };
                cell.Add(image);
                row.Add(cell);
            }
            preview.Add(row);
            var prompt = new VisualElement { style = { justifyContent = Justify.Center } };
            preview.Add(prompt);
            preview.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                // Reserve one square per image before rendering. Compare never allocates on open.
                float side = Mathf.Min(preview.contentRect.width / images.Length, WhimShaderImportComparison.Size);
                if (side <= 0 || !float.IsFinite(side)) return;
                foreach (var image in images) image.style.height = side;
                prompt.style.minHeight = comparison == null ? side : 0;
            });
            prompt.Add(status);
            var compare = new Button { text = "Compare", name = "compare", style = { alignSelf = Align.Center } };
            compare.clicked += () =>
            {
                foreach (var image in images) { image.image = null; image.style.display = DisplayStyle.None; }
                ClearComparison();
                try
                {
                    comparison = render();
                    if (comparison == null) return;
                    for (int i = 0; i < images.Length; i++)
                    {
                        images[i].image = comparison.images[i];
                        images[i].style.display = DisplayStyle.Flex;
                    }
                    status.text = comparison.Summary;
                    compare.text = "Compare Again";
                    row.style.display = DisplayStyle.Flex;
                    prompt.style.minHeight = 0;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                {
                    status.text = "Comparison unavailable. " + ex.Message;
                    row.style.display = DisplayStyle.None;
                    compare.text = "Compare";
                }
            };
            prompt.Add(compare);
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
                if (NeedsReview(Read))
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
