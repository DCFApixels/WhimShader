using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // The launcher renews this run's file only after ALL counters pass. Check
    // synchronously at expensive boundaries, even if Editor updates are blocked.
    internal sealed class ValidationMemoryGuard : IDisposable
    {
        readonly string path;
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        readonly int deadlineMs;
        internal bool SuspendDraws;
        internal bool Light;
        long nextPoll;
        string failure;

        internal ValidationMemoryGuard(string monitor, int timeoutSeconds)
        {
            if (!Guid.TryParseExact(monitor, "N", out var id))
                throw new ArgumentException("A live memory monitor is required.", nameof(monitor));
            path = Path.GetFullPath(Path.Combine("Temp", "WhimShader", $"memory-{id:N}.live"));
            // Expire before the Pipeline timeout so the fixture can unwind.
            deadlineMs = (timeoutSeconds - 5) * 1000;
            Check();
            Application.logMessageReceived += OnLog;
        }

        public void Dispose() => Application.logMessageReceived -= OnLog;

        // A shader compiler can exhaust its own budget between system samples.
        void OnLog(string message, string stack, LogType type)
        {
            if (type != LogType.Log) ReportError(message);
        }

        internal void ReportError(string message)
        {
            if (failure != null || string.IsNullOrEmpty(message)) return;
            if (message.IndexOf("out of memory", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("out of video memory", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("OutOfMemoryException", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("E_OUTOFMEMORY", StringComparison.OrdinalIgnoreCase) >= 0)
                failure = "Unity reported insufficient memory. Validation stopped.";
        }

        // UI callbacks stop scheduling work without throwing into the Editor.
        // The owning task throws at its next checkpoint and runs its finally blocks.
        internal bool Stopped
        {
            get
            {
                if (failure != null) return true;
                long now = clock.ElapsedMilliseconds;
                if (now < nextPoll) return false;
                nextPoll = now + 50;
                try
                {
                    DateTime last = File.GetLastWriteTimeUtc(path);
                    double age = (DateTime.UtcNow - last).TotalSeconds;
                    if (now >= deadlineMs) failure = "Validation time budget exhausted.";
                    else if (age < 0 || age >= 5) failure = "Memory monitor stopped or telemetry expired.";
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    failure = "Cannot verify memory monitor. " + e.Message;
                }
                return failure != null;
            }
        }

        internal void Check(bool immediate = true)
        {
            if (immediate) nextPoll = 0;
            if (Stopped) throw new OperationCanceledException(failure);
        }
    }

    // Own only assets created for this run. Never reuse or delete a user's directory.
    internal sealed class WhimShaderValidationFixture : IDisposable
    {
        const string Root = "Assets/WhimShaderValidation";
        readonly string rootGuid, folderGuid;
        internal readonly string folder;
        internal WhimShaderWindow Window { get; private set; }

        readonly ValidationMemoryGuard guard;
        internal WhimShaderValidationFixture(ValidationMemoryGuard guard = null)
        {
            this.guard = guard;
            guard?.Check();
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
            guard?.Check();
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
            guard?.Check();
            if (Window != null || Path.GetDirectoryName(path)?.Replace('\\', '/') != folder) throw new InvalidOperationException();
            Window = ScriptableObject.CreateInstance<WhimShaderWindow>();
            Window.validationGuard = guard;
            Window.OpenFixture(path, frameAll);
            guard?.Check();
            return Window;
        }

        public void Dispose()
        {
            try
            {
                if (Window != null)
                {
                    try { if (Window.Graph?.owner != null) Undo.ClearUndo(Window.Graph.owner); }
                    finally { Window.ClosePreviewValidationFixture(); }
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
        internal ValidationMemoryGuard validationGuard;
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
            validationGuard?.Check();
            LoadGraph();
            validationGuard?.Check();
            CreateGUI();
        }
    }
}
