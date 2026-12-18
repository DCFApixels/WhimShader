using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // A window's unsaved graph revision and its last observed disk revision are independent.
    [Serializable]
    internal sealed class WhimShaderDocument
    {
        [SerializeField] string guid;
        [SerializeField] string diskHash;

        internal string Read(string path)
        {
            string json = File.ReadAllText(path);
            guid = AssetDatabase.AssetPathToGUID(path);
            diskHash = WhimShaderApi.Hash(json);
            return json;
        }

        internal string Resolve(string fallback)
        {
            if (string.IsNullOrEmpty(guid)) return fallback;
            var current = AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(current) ? fallback : current;
        }

        internal void Check(string path)
        {
            if (string.IsNullOrEmpty(guid) || !File.Exists(path) ||
                AssetDatabase.AssetPathToGUID(path) != guid || AssetDatabase.GUIDToAssetPath(guid) != path ||
                WhimShaderApi.Hash(File.ReadAllText(path)) != diskHash)
                throw new IOException("Graph changed or was removed on disk. Save As a new file or reopen the graph.");
            if (!AssetDatabase.IsOpenForEdit(path) || (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                throw new IOException("Graph is read-only. Check it out or use Save As.");
        }

        internal void Save(string path, string json)
        {
            WhimShaderWindow.WriteAtomic(path, json, this);
            diskHash = WhimShaderApi.Hash(json);
        }
    }
}
