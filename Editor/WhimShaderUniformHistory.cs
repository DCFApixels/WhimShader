using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;

namespace DCFApixels.WhimShader
{
    // One small Undo target per edited numeric property, reused across gestures.
    // Hold only its id and value, never an obsolete graph, view or material.
    internal sealed class WhimShaderUniformHistory : ScriptableObject
    {
        [SerializeField] internal string propertyId;
        [SerializeField] PropertyType type;
        [SerializeField] Vector4 value;
        [SerializeField] int revision;
        [System.NonSerialized] int applied;

        void OnEnable() => applied = revision;

        static Vector4 Read(AbstractShaderProperty property) => property switch
        {
            Vector1ShaderProperty scalar => new Vector4(scalar.value, 0, 0, 0),
            VectorShaderProperty vector => vector.value,
            ColorShaderProperty color => color.value,
            BooleanShaderProperty toggle => new Vector4(toggle.value ? 1 : 0, 0, 0, 0),
            _ => throw new System.ArgumentException("Expected a numeric shader property.")
        };

        internal void Record(AbstractShaderProperty property, string label, System.Action edit)
        {
            type = property.propertyType;
            value = Read(property);
            Undo.RegisterCompleteObjectUndo(this, label);
            edit();
            value = Read(property);
            applied = ++revision;
        }

        internal void Restore(GraphData graph, WhimShaderParametersPanel panel)
        {
            if (revision == applied) return;
            applied = revision;
            var property = graph.properties.FirstOrDefault(p => p.objectId == propertyId);
            // A grouped operation can also delete or replace the property.
            if (property == null || property.propertyType != type || !WhimShaderPreviewHistory.Numeric(property) ||
                Read(property).Equals(value)) return;
            switch (property)
            {
                case Vector1ShaderProperty scalar: scalar.value = value.x; break;
                case VectorShaderProperty vector: vector.value = value; break;
                case ColorShaderProperty color: color.value = value; break;
                case BooleanShaderProperty toggle: toggle.value = value.x != 0; break;
            }
            panel.ValueChanged(property);
        }
    }

    public sealed partial class WhimShaderWindow
    {
        [SerializeField] List<WhimShaderUniformHistory> uniformHistory = new();
        bool restoreUniforms;

        void EditUniform(AbstractShaderProperty property, string label, System.Action edit)
        {
            WhimShaderUniformHistory history = null;
            foreach (var item in uniformHistory)
                if (item != null && item.propertyId == property.objectId) { history = item; break; }
            if (history == null)
            {
                history = CreateInstance<WhimShaderUniformHistory>();
                history.hideFlags = HideFlags.HideAndDontSave;
                history.propertyId = property.objectId;
                uniformHistory.Add(history);
            }
            history.Record(property, label, edit);
        }

        void ReleaseUniforms()
        {
            foreach (var item in uniformHistory)
            {
                if (item == null) continue;
                Undo.ClearUndo(item);
                DestroyImmediate(item);
            }
            uniformHistory.Clear();
            restoreUniforms = false;
        }
    }
}
