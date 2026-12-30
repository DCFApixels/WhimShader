using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Kind = DCFApixels.WhimShader.ShaderGraphPanelKind;
using Anchor = DCFApixels.WhimShader.ShaderGraphPanelAnchor;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckPanels(string monitor) =>
            CheckGraphView(monitor, "Panels", host => host.CheckPanelLayout());

        async Task<object> CheckPanelLayout()
        {
            var checks = new List<string>();
            void Verify(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException($"Panels ({checks.Count} passed) {label}");
                checks.Add(label);
            }
            async Task Settle()
            {
                validationGuard.Check();
                nextUpdate = nextEdit = 0;
                Update();
                Repaint();
                await Task.Delay(230);
                validationGuard.Check();
            }
            static void Command(ToolbarMenu menu, string name) =>
                menu.menu.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == name).Execute();
            static void Key(VisualElement target, EventModifiers mods = EventModifiers.None)
            {
                using var e = KeyDownEvent.GetPooled('\t', KeyCode.Tab, mods);
                e.target = target;
                target.SendEvent(e);
            }
            // Route through UI Toolkit picking and the real header manipulator, without OS input.
            static void Click(VisualElement element, int count, float x = .5f)
            {
                var rect = element.worldBound;
                var at = new Vector2(rect.x + x * rect.width, rect.center.y);
                var hit = element.panel.Pick(at);
                if (hit == null || hit != element && !element.Contains(hit))
                    throw new InvalidOperationException($"Header {element.name} {rect} missed at {at}, hit {hit?.name} ({hit?.GetType().Name})");
                using var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, mousePosition = at, button = 0, clickCount = count });
                down.target = hit;
                hit.SendEvent(down);
                var capture = element.panel.GetCapturingElement(PointerId.mousePointerId) as VisualElement;
                using var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, mousePosition = at, button = 0, clickCount = count });
                up.target = capture ?? hit;
                (capture ?? hit).SendEvent(up);
            }
            static bool Near(float a, float b) => Mathf.Abs(a - b) <= 1.5f;
            static TabView Group(VisualElement item) => item.GetFirstAncestorOfType<TabView>();
            static VisualElement Bar(VisualElement group) => group.Q(className: "whimshader-shader-graph-panel-header");
            static void Fold(VisualElement group, bool value) => Command(group.Q<ToolbarMenu>("panel-menu"), value ? "Collapse" : "Expand");
            Graph.ValidateGraph();
            CreateGUI();
            await Settle();
            var preview = rootVisualElement.Q<WhimShaderFinalPreviewPanel>();
            var view = rootVisualElement.Q<ToolbarMenu>("graph-view-menu");
            var canvas = editor.graphView;
            var upper = Group(parameterPanel);
            var lower = Group(nodePalette);
            var tools = upper.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            var settings = settingsPanel.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            var upperNode = (ShaderGraphPanelLayoutNode)upper.userData;
            var stack = layout.Find(layout.hosts.Single(h => layout.Members(h.root).Contains(Kind.Parameters)).root);
            // Wait for the native splitter to apply the saved weights after the
            // first geometry pass before recording the reference dimensions.
            bool Ready() => upper.worldBound.height > 0 && Near(upper.worldBound.height,
                (upper.worldBound.height + lower.worldBound.height) * stack.weights[0]);
            for (int i = 0; i < 6 && !Ready(); i++) await Settle();
            if (!Ready()) throw new InvalidOperationException($"Initial split did not settle {upper.worldBound} {lower.worldBound}");
            var placement = tools.Placement.bounds;
            var full = tools.Bounds;
            var top = upper.worldBound;
            var bottom = lower.worldBound;
            var graphTransform = canvas.viewTransform.matrix;
            var snapshot = JsonUtility.ToJson(layout);
            canvas.Focus();
            Key(canvas);
            await Settle();
            Verify(workspace.TemporarilyHidden && rootVisualElement.Query<ShaderGraphFloatingPanel>().ToList()
                .All(p => p.resolvedStyle.display == DisplayStyle.None) && view.worldBound.height > 0 && !preview.CanDraw,
                "Tab hides all floating panels and keeps toolbar");
            Key(canvas);
            await Settle();
            Verify(!workspace.TemporarilyHidden && preview.CanDraw && graphTransform == canvas.viewTransform.matrix &&
                tools.Bounds == full && snapshot == JsonUtility.ToJson(layout), "Tab preserves canvas, placement and saved layout");
            var field = new TextField();
            canvas.Add(field);
            Key(field);
            field.RemoveFromHierarchy();
            Key(canvas, EventModifiers.Shift);
            Verify(!workspace.TemporarilyHidden, "Text field and Shift+Tab keep focus navigation");

            Click(upper.activeTab.tabHeader, 2);
            await Settle();
            Verify(upperNode.collapsed && Near(upper.worldBound.height, Bar(upper).worldBound.height) &&
                lower.worldBound.height > bottom.height && Near(lower.worldBound.yMin, upper.worldBound.yMax),
                $"Fold top into header, grow bottom ({upper.worldBound.height}, {Bar(upper).worldBound.height}, {lower.worldBound.height})");
            Fold(lower, true);
            await Settle();
            Verify(Near(tools.Bounds.height, Bar(upper).worldBound.height + Bar(lower).worldBound.height + 2) &&
                tools.Bounds.y == 0 && tools.Placement.bounds == placement, "Stack headers at top without losing stretch");
            Click(parameterPanel.Inspector.GetFirstAncestorOfType<Tab>().tabHeader, 1);
            await Settle();
            Verify(!upperNode.collapsed && upperNode.selected == Kind.Inspector && tools.Bounds == full &&
                Near(lower.worldBound.height, Bar(lower).worldBound.height), "Click inactive tab to expand and select");
            Fold(lower, false);
            await Settle();
            Verify(Near(upper.worldBound.height, top.height) && Near(lower.worldBound.height, bottom.height) &&
                Group(parameterPanel) == upper && Group(nodePalette) == lower,
                $"Restore split proportions and live controls ({top.height}/{bottom.height} to {upper.worldBound.height}/{lower.worldBound.height})");

            var header = preview.Q("layer-preview-header");
            var initial = preview.Bounds;
            Click(header, 2, .08f);
            Fold(upper, true);
            Command(view, "Shader Settings · Node Settings");
            await Settle();
            Verify(preview.Collapsed && !preview.CanDraw && Near(initial.yMax, preview.Bounds.yMax) &&
                Near(preview.Bounds.height, header.worldBound.height + 2), "Shader Preview collapses against bottom edge");
            Command(view, "Hide Panels (Tab)");
            await Settle();
            var stored = JsonUtility.FromJson<ShaderGraphWorkspaceLayout>(JsonUtility.ToJson(layout));
            stored.Validate();
            Verify(stored.collapsePreview && stored.Find(upperNode.id).collapsed && stored.Find(upperNode.id).selected == Kind.Inspector &&
                !stored.hidePreview && stored.hosts.Count(h => h.hidden) == 1, "Persist only explicit visibility and collapsed state");
            Command(view, "Hide Panels (Tab)");
            await Settle();
            Verify(settings.resolvedStyle.display == DisplayStyle.None && upperNode.collapsed && preview.Collapsed &&
                preview.resolvedStyle.display != DisplayStyle.None, "Restore mixed visibility");
            Click(header, 2);
            await Settle();
            Verify(preview.CanDraw && preview.Bounds == initial, "Restore preview size and position");
            workspace.Reveal(Kind.Parameters);
            await Settle();
            Verify(!upperNode.collapsed && upperNode.selected == Kind.Parameters, "Reveal expands a collapsed destination");
            Fold(upper, true);
            Click(header, 2, .08f);
            Command(view, "Reset Layout");
            await Settle();
            Verify(!layout.treeNodes.Any(n => n.collapsed) && !layout.hosts.Any(h => h.hidden) && preview.CanDraw,
                "Reset Layout clears all folds");

            // Independent, nested three-way split using the production workspace and styles.
            var test = new ShaderGraphWorkspaceLayout();
            var parts = new Dictionary<Kind, VisualElement>();
            string Leaf(Kind kind)
            {
                parts.Add(kind, new VisualElement());
                return test.Tabs(new[] { kind }).id;
            }
            var row = test.Split(ShaderGraphPanelGrouping.SideBySide, Leaf(Kind.Parameters), Leaf(Kind.Inspector), Leaf(Kind.Nodes));
            var root = test.Split(ShaderGraphPanelGrouping.Sections, row.id, Leaf(Kind.ShaderSettings));
            test.hosts.Add(new ShaderGraphPanelHostLayout { root = root.id, placement = new(new Rect(0, 0, 840, 400), Anchor.None) });
            var body = rootVisualElement.Q("whimshader-body");
            using var nested = new ShaderGraphPanelWorkspace(body, parts, test, () => { });
            await Settle();
            var a = Group(parts[Kind.Parameters]);
            var b = Group(parts[Kind.Inspector]);
            var c = Group(parts[Kind.Nodes]);
            var d = Group(parts[Kind.ShaderSettings]);
            var w = a.worldBound.width;
            var h = d.worldBound.height;
            Fold(b, true);
            await Settle();
            Verify(Near(b.worldBound.width, Bar(b).worldBound.width) && b.worldBound.width < w / 2 &&
                Near(Bar(b).worldBound.height, b.worldBound.height) && Near(a.worldBound.width, c.worldBound.width) &&
                a.worldBound.width > w && Near(d.worldBound.height, h),
                $"Middle vertical strip ({a.worldBound.width}, {b.worldBound.width}, {c.worldBound.width}, bar {Bar(b).worldBound})");
            Click(b.activeTab.tabHeader, 1);
            await Settle();
            Verify(Near(a.worldBound.width, w) && Near(b.worldBound.width, w),
                $"Rotated tab restores three-way split ({w} to {a.worldBound.width}/{b.worldBound.width}/{c.worldBound.width})");
            Fold(a, true); Fold(b, true); Fold(c, true);
            await Settle();
            Verify(Near(a.worldBound.height, Bar(a).worldBound.height) && d.worldBound.height > h, "Fold a nested row");
            Fold(d, true);
            await Settle();
            var moving = d.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            var original = moving.Placement.bounds;
            moving.Drag(moving.Bounds, new Vector2(2000, 2000), 0);
            await Settle();
            Verify(moving.Placement.anchor == (Anchor.Bottom | Anchor.Right) && moving.Placement.bounds.size == original.size &&
                Near(moving.Bounds.yMax, body.contentRect.height), "Move folded window, snap bottom right and retain expanded size");
            Fold(d, false);
            await Settle();
            Verify(moving.Bounds.size == original.size && Near(moving.Bounds.yMax, body.contentRect.height), "Expand at new anchor");
            return new { passed = true, checks };
        }
    }
}
