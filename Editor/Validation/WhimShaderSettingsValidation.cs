using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        internal static GraphData SettingsFixture(Action check)
        {
            // Reuse the keyword import fixture with two pass-specific render states.
            string source = VariantShader("Settings", "", "", Copper, true);
            int start = source.IndexOf("Pass {", StringComparison.Ordinal);
            int end = source.LastIndexOf(" } } }", StringComparison.Ordinal) + 2;
            string rim = source.Substring(start, end - start)
                .Replace("Pass {", "Pass { Name \"Rim\"").Replace("UniversalForward", "WhimRim")
                .Replace("ZWrite [_Write]", "ZWrite Off");
            source = source.Insert(end, "\n" + rim);
            var shader = ShaderUtil.CreateShaderAsset(source, false);
            shader.hideFlags = HideFlags.HideAndDontSave;
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3007 };
            try
            {
                material.SetFloat("_Src", 5);
                material.SetFloat("_Dst", 10);
                material.SetFloat("_Cull", 2);
                material.SetFloat("_DepthMode", 4);
                var report = WhimShaderLabImport.Convert(source, check, material: material);
                if (!report.Ready) throw new InvalidOperationException(report.Summary());
                return WhimShaderApi.Clone(null, report.json);
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(shader);
            }
        }
    }

    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckShaderSettings(string monitor) =>
            CheckGraphView(monitor, "Shader Settings", host => host.ValidateShaderSettings(monitor));

        async Task<object> ValidateShaderSettings(string monitor)
        {
            var checks = new List<string>();
            var folder = Directory.CreateDirectory(Path.GetFullPath("Temp/WhimShader/ShaderSettings/" + monitor)).FullName;
            void Check(bool ok, string reason)
            {
                validationGuard.Check();
                if (!ok) throw new InvalidOperationException(reason + " · " + folder);
                checks.Add(reason);
            }
            async Task Layout()
            {
                validationGuard.Check();
                SyncEdit();
                Repaint();
                await Task.Delay(200);
                validationGuard.Check();
            }
            VisualElement Primary() => shaderSettings.Q("shader-surface");
            Foldout Advanced() => shaderSettings.Q<Foldout>("shader-advanced");
            Foldout Imports() => shaderSettings.Q<Foldout>("shader-imports");
            ShaderGraphFloatingPanel Panel() => settingsPanel.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            PropertyRow Row(VisualElement root, string title) => root.Query<PropertyRow>().ToList()
                .SingleOrDefault(row => (row.label as Label)?.text == title);
            void SaveImage(string name) => CaptureRoutingNode(Panel(), Path.Combine(folder, name + ".png"));
            string Generated() => WhimShaderRerouteNode.Generate(Graph, null, GenerationMode.ForReals,
                "Hidden/WhimShader/SettingsUI", true).generatedShader;
            void History(string label, Action edit, Func<bool> current)
            {
                Undo.IncrementCurrentGroup();
                edit();
                Undo.FlushUndoRecordObjects();
                Check(current() && Undo.GetCurrentGroupName() == label, label);
                Undo.IncrementCurrentGroup();
                Undo.PerformUndo();
                FlushHistory();
                Check(!current(), "Undo " + label);
                Undo.PerformRedo();
                FlushHistory();
                Check(current(), "Redo " + label);
            }

            layout.hidePreview = true;
            CreateGUI();
            await Layout();
            float defaultHeight = Panel().Placement.bounds.height;
            SaveImage("Surface");
            Panel().Placement.bounds.height = 484;
            Panel().Place();
            await Layout();
            var titles = Primary().Query<PropertyRow>().ToList().Select(row => (row.label as Label)?.text);
            Check(titles.SequenceEqual(new[] { "Surface Type", "Render Face", "Alpha Clipping", "Cast Shadows", "Receive Shadows" }),
                "Opaque controls");
            Check(!Advanced().value && !shaderSettings.Q<Foldout>("custom-passes").value && Imports() == null &&
                !((Foldout)nodeSettings.GraphSettings).value, "Default foldouts");
            var graphOptions = (Foldout)nodeSettings.GraphSettings;
            graphOptions.value = true;
            await Layout();
            Check(graphOptions.Query(className: "whimshader-surface-option").ToList().All(
                row => row.resolvedStyle.display == DisplayStyle.None), "No repeated surface controls in Graph Settings");
            graphOptions.value = false;
            Advanced().value = true;
            Row(Primary(), "Surface Type").Q<EnumField>().value = SurfaceType.Transparent;
            await Layout();
            Check(Advanced().value && Row(Primary(), "Blending Mode") != null &&
                Row(Advanced(), "Allow Material Override") != null, "Conditional blend and material override");
            Row(Advanced(), "Override Depth").Q<Toggle>().value = true;
            await Layout();
            Check(Row(Advanced(), "Depth Test") != null && Row(Advanced(), "Write Depth") != null, "Native depth controls");
            SaveImage("Advanced");
            Advanced().value = false;
            History("Change Alpha Clip", () => Row(Primary(), "Alpha Clipping").Q<Toggle>().value = true,
                () => Graph.activeTargets.OfType<UniversalTarget>().Single().alphaClip);
            await Layout();
            Check(Graph.GetNodes<BlockNode>().Any(n => n.descriptor == BlockFields.SurfaceDescription.AlphaClipThreshold),
                "Clipping updates Fragment");
            shaderSettings.Q<WhimCustomPassSettings>().AddPass(null);
            await Layout();
            var added = shaderSettings.Q<TextField>("pass-name").worldBound;
            Check(added.yMin >= shaderSettings.contentViewport.worldBound.yMin &&
                added.yMax <= shaderSettings.contentViewport.worldBound.yMax, "New custom pass is visible");

            DisposeView();
            ReleaseTopology();
            ReleaseUniforms();
            ReleaseMoves();
            Undo.ClearUndo(graphObject);
            DestroyImmediate(graphObject);
            graphObject = WhimShaderExpansionValidation.SettingsFixture(() => validationGuard.Check()).owner;
            CreateGUI();
            Panel().Placement.bounds.height = defaultHeight;
            Panel().Place();
            await Layout();
            SaveImage("Imported");
            Check(Imports() != null && !Imports().value && Imports().Q<Toggle>("match-source-lighting").value &&
                Imports().Q<Label>("import-queue").text.Contains("3007"), "Import options and material queue");
            Button Face() => Primary().Q<Button>("imported-Cull");
            Check(Face().text.Contains("Front") && Face().tooltip.Contains("_WSState_Cull") &&
                Primary().Q<Button>("imported-Blend").text.Contains("Alpha") &&
                Advanced().Q<Button>("imported-ZWrite") != null, "Bound Forward controls");
            var pass = WhimCustomPass.Target(Graph).customPasses.Single();
            var custom = shaderSettings.Q<WhimCustomPassSettings>();
            custom.Q<Foldout>("custom-passes").value = true;
            var rim = custom.Q<Foldout>("custom-pass-" + pass.id);
            rim.value = true;
            Check(rim.Q<Button>("imported-Cull") != null && Row(rim, "ZWrite").Q<EnumField>() != null,
                "Pass-local overrides leave literal ZWrite editable");
            custom.Q<Foldout>("custom-passes").value = false;
            var property = (Vector1ShaderProperty)Graph.properties.Single(p => p.referenceName == "_WSState_Cull");
            property.value = 0;
            parameterPanel.ValueChanged(property);
            Check(Face().text.Contains("Both"), "Bound default refresh");
            property.value = 2;
            parameterPanel.ValueChanged(property);
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = Face();
                Face().SendEvent(submit);
            }
            await Layout();
            var controls = Imports().Q<Toggle>("use-imported-states").worldBound;
            Check(controls.yMin >= shaderSettings.contentViewport.worldBound.yMin &&
                controls.yMax <= shaderSettings.contentViewport.worldBound.yMax, "Imported value reveals its control");
            SaveImage("ImportControls");
            Panel().Placement.bounds.height = 484;
            Panel().Place();
            await Layout();
            SaveImage("Sources");
            Check(Imports().value && Generated().Contains("Cull [_WSState_Cull]"), "Open active import and retain shader binding");
            shaderSettings.scrollOffset = Vector2.zero;
            Panel().Placement.bounds.width = 232;
            Panel().Place();
            await Layout();
            SaveImage("Narrow");
            var bounds = shaderSettings.contentViewport.worldBound;
            var button = Face().worldBound;
            Check(button.width > 0 && button.xMax <= bounds.xMax + 1 && button.xMin >= bounds.xMin &&
                button.xMin >= Row(Primary(), "Render Face").label.worldBound.xMax - 1, "Narrow dock");
            History("Change Imported Render States", () => Imports().Q<Toggle>("use-imported-states").value = false,
                () => !WhimCustomPass.Target(Graph).UseImportedStates);
            await Layout();
            Check(Imports().value && Face() == null && Row(Primary(), "Render Face").Q<EnumField>() != null &&
                !Generated().Contains("Cull [_WSState_Cull]"), "Manual controls and generated state");
            History("Change Imported Lighting Variants", () => Imports().Q<Toggle>("match-source-lighting").value = false,
                () => !WhimCustomPass.Target(Graph).MatchSourceLighting);
            await Layout();
            Check(!WhimCustomPass.Target(Graph).UseImportedStates, "Lighting is independent");
            Imports().Q<Toggle>("use-imported-states").value = true;
            await Layout();
            Check(Face() != null && Generated().Contains("Cull [_WSState_Cull]"), "Restore imported values");
            return new { passed = true, checks, folder };
        }
    }
}
