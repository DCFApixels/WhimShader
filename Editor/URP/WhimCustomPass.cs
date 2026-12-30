using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEngine;
using UnityEngine.Rendering;
using RenderState = UnityEditor.ShaderGraph.RenderState;

namespace DCFApixels.WhimShader
{
    [Serializable]
    internal sealed class WhimCustomPass
    {
        internal enum Faces { Front, Back, Both }
        internal enum Blending { Disabled, Alpha, Premultiply, Additive, Multiply, StraightAlpha, PremultipliedInput, Add }
        internal enum WriteDepth { Off, On }
        internal enum Comparison { Never, Less, Equal, LEqual, Greater, NotEqual, GEqual, Always }
        [Flags] internal enum Channels { None = 0, R = 1, G = 2, B = 4, A = 8, RGBA = 15 }

        public string id, name, lightMode;
        public WhimLightingVariants lightingVariants;
        public WhimImportedStates importedStates;
        // Opt in only for new passes. Never infer ownership of a tag in an existing graph.
        public bool followName;
        public Faces faces;
        public Blending blend;
        public WriteDepth zWrite;
        public Comparison zTest = Comparison.LEqual;
        public Channels colorMask = Channels.RGBA;
        public bool stencil;
        public int reference, readMask = 255, writeMask = 255;
        public Comparison compare = Comparison.Always;
        public StencilOp pass, fail, zFail;

        static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        {
            "Whim Forward", "Forward", "UniversalForward", "UniversalForwardOnly", "UniversalGBuffer",
            "Universal2D", "SRPDefaultUnlit", "ShadowCaster", "DepthOnly", "DepthNormals", "DepthNormalsOnly",
            "MotionVectors", "XRMotionVectors", "Meta", "SceneSelectionPass", "ScenePickingPass", "Picking",
            "UniversalForwardOnlyBack", "UniversalForwardBack", "Always"
        };

        internal static bool IsReserved(string tag) => Reserved.Contains(tag);

        internal static WhimSurfaceSubTarget Target(GraphData graph) =>
            graph?.activeTargets.OfType<UniversalTarget>().FirstOrDefault()?.activeSubTarget as WhimSurfaceSubTarget;

        internal static string Error(IReadOnlyList<WhimCustomPass> all, WhimCustomPass item, string value, bool tag)
        {
            if (string.IsNullOrWhiteSpace(value) || !Regex.IsMatch(value, tag ?
                @"\A[A-Za-z_][A-Za-z0-9_.-]*\z" : @"\A[A-Za-z_][A-Za-z0-9_ .-]*\z"))
                return tag ? "Use a Light Mode identifier without spaces." : "Start with a letter or underscore. Use letters, digits, spaces, dots or hyphens.";
            if (Reserved.Contains(value) || (!tag && WhimShaderPassSwitchNode.StandardChoices.Any(c =>
                string.Equals(c.label, value, StringComparison.OrdinalIgnoreCase))))
                return "This name is reserved for a standard pass.";
            if (all.Any(p => p != item && string.Equals(tag ? p.lightMode : p.name, value, StringComparison.OrdinalIgnoreCase)))
                return tag ? "Light Mode must be unique." : "Pass names must be unique.";
            return null;
        }

        internal enum Preset { Default, Outline, ObjectMask, DepthOnly, StencilWrite, Additive }
        internal static readonly (Preset value, string label)[] Presets =
        {
            (Preset.Default, "Default"), (Preset.Outline, "Outline"), (Preset.ObjectMask, "Object Mask"),
            (Preset.DepthOnly, "Depth Only"), (Preset.StencilWrite, "Stencil Write"), (Preset.Additive, "Additive")
        };

        internal void Rename(List<WhimCustomPass> all, string value)
        {
            name = value;
            if (!followName) return;
            var tag = value.Replace(" ", "");
            if (Reserved.Contains(tag)) tag = "Whim" + tag;
            lightMode = tag;
            for (int i = 2; Error(all, this, lightMode, true) != null; i++)
                lightMode = tag + i;
        }

        internal static WhimCustomPass Add(List<WhimCustomPass> all, WhimCustomPass original = null,
            Preset preset = Preset.Default)
        {
            var p = original != null ? (WhimCustomPass)original.MemberwiseClone() : preset switch
            {
                Preset.Outline => new WhimCustomPass { faces = Faces.Back },
                Preset.ObjectMask => new WhimCustomPass { colorMask = Channels.R },
                Preset.DepthOnly => new WhimCustomPass { colorMask = Channels.None, zWrite = WriteDepth.On },
                Preset.StencilWrite => new WhimCustomPass { colorMask = Channels.None, stencil = true,
                    reference = 1, pass = StencilOp.Replace },
                Preset.Additive => new WhimCustomPass { blend = Blending.Additive },
                _ => new WhimCustomPass()
            };
            p.id = Guid.NewGuid().ToString("N");
            p.followName = true;
            string label = original?.name ?? (preset switch
            {
                Preset.Default => "Custom Pass",
                Preset.DepthOnly => "Custom Depth Only",
                _ => Presets.First(option => option.value == preset).label
            });
            string tag = original?.lightMode ?? label.Replace(" ", "");
            p.name = label;
            p.lightMode = tag;
            for (int i = 2; Error(all, p, p.name, false) != null || Error(all, p, p.lightMode, true) != null; i++)
            {
                p.name = label + " " + i;
                p.lightMode = tag + i;
            }
            all.Add(p);
            return p;
        }

        internal static void Remove(GraphData graph, WhimCustomPass item)
        {
            if (!Target(graph).customPasses.Remove(item)) return;
            foreach (var node in graph.GetNodes<WhimShaderPassSwitchNode>().ToArray())
                node.Forget(item);
        }

        // Reuse Forward's stage descriptors, shader pass macros and URP includes.
        // Custom passes require an explicit tag request. Only the final preview
        // can opt in, without affecting exported shaders or individual nodes.
        internal PassDescriptor Build(PassDescriptor forward)
        {
            var result = forward;
            result.displayName = name;
            result.lightMode = lightMode;
            result.useInPreview = false;
            result.renderStates = new RenderStateCollection
            {
                RenderState.Cull(faces switch { Faces.Back => "Front", Faces.Both => "Off", _ => "Back" }),
                RenderState.ZWrite(zWrite.ToString()),
                RenderState.ZTest(zTest.ToString()),
                RenderState.Blend(blend switch
                {
                    Blending.Alpha => "Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha",
                    Blending.Premultiply or Blending.PremultipliedInput => "Blend One OneMinusSrcAlpha",
                    Blending.StraightAlpha => "Blend SrcAlpha OneMinusSrcAlpha",
                    Blending.Add => "Blend One One",
                    Blending.Additive => "Blend SrcAlpha One",
                    Blending.Multiply => "Blend DstColor Zero",
                    _ => "Blend Off"
                }),
                RenderState.ColorMask("ColorMask " + Mask())
            };
            if (stencil)
                result.renderStates.Add(RenderState.Stencil(new StencilDescriptor
                {
                    Ref = Mathf.Clamp(reference, 0, 255).ToString(),
                    ReadMask = Mathf.Clamp(readMask, 0, 255).ToString(),
                    WriteMask = Mathf.Clamp(writeMask, 0, 255).ToString(),
                    Comp = compare.ToString(),
                    Pass = StencilExtensions.StencilOpToShaderLabString(pass),
                    Fail = StencilExtensions.StencilOpToShaderLabString(fail),
                    ZFail = StencilExtensions.StencilOpToShaderLabString(zFail)
                }));
            result.defines = new DefineCollection(forward.defines);
            Define("WHIM_CUSTOM_PASS");
            if (blend == Blending.Premultiply) Define("WHIM_CUSTOM_PREMULTIPLY");
            return result;

            void Define(string key) => result.defines.Add(new KeywordDescriptor
            {
                referenceName = key, type = KeywordType.Boolean, definition = KeywordDefinition.Predefined
            }, 1);
        }

        string Mask()
        {
            string value = "";
            for (int i = 0; i < 4; i++)
                if (((int)colorMask & (1 << i)) != 0) value += "RGBA"[i];
            return value.Length == 0 ? "0" : value;
        }
    }
}
