// Adapted from WhimTex ShaderExecutableCache and ShaderProgramSourceRevision.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderPreviewService
    {
        // Only idle shaders are owned here. Taking one transfers ownership to a
        // single Entry. Materials, render targets and graph objects stay out.
        const int ProgramLimit = 6;
        const long ProgramByteLimit = 2 * 1024 * 1024;
        readonly List<(string source, Shader shader, bool final, long bytes)> programs = new(ProgramLimit);
        long programBytes;
        HashSet<string> pendingSources;
        internal int ProgramHits { get; private set; }

        Shader TakeProgram(string source, bool isFinal)
        {
            for (int i = programs.Count - 1; i >= 0; --i)
            {
                var p = programs[i];
                if (p.final != isFinal || p.source != source) continue;
                RemoveProgram(i, false);
                if (p.shader != null && !ShaderUtil.ShaderHasError(p.shader)) return p.shader;
                if (p.shader != null) Object.DestroyImmediate(p.shader);
            }
            return null;
        }

        void RetireProgram(Entry entry)
        {
            if (disposed || entry.compiling || entry.shader == null || entry.source == null ||
                entry.material == null || entry.error != null ||
                ShaderUtil.ShaderHasError(entry.shader) || !ShaderUtil.IsPassCompiled(entry.material, entry.compilePass)) return;
            long bytes = 2L * entry.source.Length + Profiler.GetRuntimeMemorySizeLong(entry.shader);
            if (bytes > ProgramByteLimit) return;
            while (programs.Count >= ProgramLimit || programBytes + bytes > ProgramByteLimit)
            {
                // Release the least recently returned node shader first. A run
                // of node edits must not displace the last final program.
                int oldest = 0;
                if (!entry.isFinal && programs[0].final && programs.FindLastIndex(p => p.final) == 0)
                {
                    if (programs.Count == 1) return;
                    oldest = 1;
                }
                RemoveProgram(oldest, true);
            }
            programs.Add((entry.source, entry.shader, entry.isFinal, bytes));
            programBytes += bytes;
            entry.shader = null;
            entry.ReleaseShader();
        }

        void RemoveProgram(int index, bool destroy)
        {
            var item = programs[index];
            programBytes -= item.bytes;
            programs.RemoveAt(index);
            if (destroy && item.shader != null) Object.DestroyImmediate(item.shader);
        }

        void ClearPrograms()
        {
            while (programs.Count != 0) RemoveProgram(programs.Count - 1, true);
        }

        // The importer only queues paths. Resolve dependencies and release GPU
        // objects on the next preview update, before history can rebind them.
        void QueueSourceChange(string path) =>
            (pendingSources ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(path);

        void CheckProgramSources()
        {
            if (pendingSources == null) return;
            var changes = new WhimShaderPreviewImports(pendingSources);
            pendingSources = null;
            // Use the actual compiled text even after a connection has changed.
            // Idle variants no longer have a corresponding live graph branch.
            for (int i = programs.Count - 1; i >= 0; --i)
                if (changes.Affects(programs[i].source)) RemoveProgram(i, true);
            Refresh(final);
            foreach (var entry in entries.Values) Refresh(entry);

            void Refresh(Entry entry)
            {
                if (!changes.Affects(entry.source) && !changes.AffectsBindings(entry.dependencies)) return;
                if (entry.isFinal) SourceInvalidated?.Invoke();
                entry.ReleaseShader();
                entry.Invalidate(true);
            }
        }
    }
}
