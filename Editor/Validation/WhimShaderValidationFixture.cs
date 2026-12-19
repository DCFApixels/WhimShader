using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // Own only assets created for this run. Never reuse or delete a user's directory.
    internal sealed class WhimShaderValidationFixture : IDisposable
    {
        const string Root = "Assets/WhimShaderValidation";
        readonly string rootGuid, folderGuid;
        internal readonly string folder;
        internal WhimShaderWindow Window { get; private set; }

        internal WhimShaderValidationFixture()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("Run in an idle Editor in Edit mode.");
            if (!AssetDatabase.IsValidFolder(Root))
            {
                if (Directory.Exists(Root) || File.Exists(Root)) throw new IOException("Occupied validation root.");
                rootGuid = AssetDatabase.CreateFolder("Assets", "WhimShaderValidation");
                if (AssetDatabase.GUIDToAssetPath(rootGuid) != Root) throw new IOException("Cannot create validation root.");
            }
            string id = Guid.NewGuid().ToString("N");
            folder = Root + "/" + id;
            folderGuid = AssetDatabase.CreateFolder(Root, id);
            if (AssetDatabase.GUIDToAssetPath(folderGuid) != folder) throw new IOException("Cannot create validation folder.");
        }

        internal string Create(JObject request)
        {
            string path = folder + "/Graph.whimshader";
            request["op"] = "create";
            request["path"] = path;
            Execute(request);
            return path;
        }

        internal static JObject Execute(JObject request, bool expected = true)
        {
            var response = JObject.Parse(WhimShaderApi.Execute(request.ToString()));
            if ((bool?)response["success"] != expected)
                throw new InvalidOperationException("Unexpected graph API result for " + request + " => " + response);
            return response;
        }

        internal WhimShaderWindow Open(string path, bool frameAll = true)
        {
            if (Window != null || Path.GetDirectoryName(path)?.Replace('\\', '/') != folder) throw new InvalidOperationException();
            Window = ScriptableObject.CreateInstance<WhimShaderWindow>();
            Window.OpenFixture(path, frameAll);
            return Window;
        }

        public void Dispose()
        {
            try
            {
                if (Window != null)
                {
                    if (Window.Graph?.owner != null) Undo.ClearUndo(Window.Graph.owner);
                    Window.ClosePreviewValidationFixture();
                }
            }
            finally
            {
                if (AssetDatabase.GUIDToAssetPath(folderGuid) != folder || !AssetDatabase.DeleteAsset(folder))
                    throw new IOException("Could not remove validation folder " + folder);
                if (!string.IsNullOrEmpty(rootGuid) && AssetDatabase.GUIDToAssetPath(rootGuid) == Root &&
                    Directory.GetFileSystemEntries(Root).Length == 0 && !AssetDatabase.DeleteAsset(Root))
                    throw new IOException("Could not remove empty validation root.");
            }
        }
    }

    public sealed partial class WhimShaderWindow
    {
        bool validationWindow;
        internal Action<long> measureUpdate;
        internal UnityEngine.UIElements.VisualElement FixtureSettings => settingsPanel;
        internal bool autoFrame = true;
        internal void OpenFixture(string path, bool frameAll)
        {
            autoFrame = frameAll;
            validationWindow = true;
            layout = new ShaderGraphWorkspaceLayout();
            layout.Reset();
            assetPath = path;
            titleContent = new GUIContent("WhimShader validation");
            Show();
            position = new Rect(35, 45, 1280, 760);
            LoadGraph();
            CreateGUI();
        }
    }
}
