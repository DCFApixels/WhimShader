using System;
using System.IO;
using UnityEditor;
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
            window.ShowUtility();
        }

        string Read()
        {
            string file = WhimShaderFunctions.PhysicalPath(sourcePath);
            if (new FileInfo(file).Length > 1048576) throw new FormatException("Select a smaller Unlit shader.");
            return File.ReadAllText(file);
        }

        void CreateGUI()
        {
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
            content.Add(new Label(report.Summary()) { enableRichText = false,
                style = { whiteSpace = WhiteSpace.Normal } });
            root.Add(content);
            var actions = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 8, flexShrink = 0 } };
            actions.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = sourcePath + "\n" + report.Summary()) { text = "Copy Report" });
            actions.Add(new VisualElement { style = { flexGrow = 1 } });
            actions.Add(new Button(Close) { text = "Cancel" });
            var save = new Button(Save) { text = "Create Graph" };
            save.SetEnabled(report.Ready);
            actions.Add(save);
            root.Add(actions);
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
