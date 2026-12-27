using System.Linq;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        static BlockNode InterpolatorOf(AbstractMaterialNode node) => node switch
        {
            BlockNode { isCustomBlock: true } declaration => declaration,
            CustomInterpolatorNode reader => reader.e_targetBlockNode,
            _ => null
        };

        void InterpolatorMenu(DropdownMenu menu, AbstractMaterialNode node)
        {
            var block = InterpolatorOf(node);
            if (block == null) return;
            if (node == block) menu.AppendAction("Create Reader", _ => CreateReader(block));
            else menu.AppendAction("Show in Vertex", _ => ShowInterpolator(block));
        }

        void ShowInterpolator(BlockNode block)
        {
            if (Graph?.GetNodeFromId(block.objectId) != block) return;
            var canvas = editor.graphView;
            if (vertexFolded) { vertexFolded = false; BindOutputMenus(); }
            var view = canvas.Query<MaterialNodeView>().Where(v => v.node == block).First();
            if (view == null) return;
            canvas.ClearSelection();
            canvas.AddToSelection(view);
            canvas.schedule.Execute(() => { if (view.panel != null && view.selected) canvas.FrameSelection(); });
        }

        void CreateReader(BlockNode block)
        {
            if (!Editable || Graph?.GetNodeFromId(block.objectId) != block) return;
            var canvas = editor.graphView;
            var content = canvas.contentViewContainer;
            var center = content.WorldToLocal(canvas.worldBound.center);
            var bounds = canvas.nodes.ToList().Select(n => content.WorldToLocal(n.worldBound)).ToList();
            var rect = new Rect(center - new Vector2(90, 12), new Vector2(180, 28));
            while (bounds.Any(b => b.Overlaps(rect))) rect.y += 36;
            EditGraphStructure("Create Interpolator Reader", () => WhimInterpolators.Read(block, rect.position));
        }

        CatalogChoice ReaderChoice(BlockNode block) => nodePalette.Entries().Select(item => item.userData)
            .OfType<CatalogChoice>().FirstOrDefault(item => item.entry.node is CustomInterpolatorNode reader &&
                reader.customBlockNodeName == block.customName);

        void BindInterpolatorGestures()
        {
            if (Graph.isSubGraph) return;
            var canvas = editor.graphView;
            BlockNode drag = null;
            Vector2 start = default;
            int pointer = -1;
            static MaterialNodeView View(IEventHandler target) =>
                target as MaterialNodeView ?? (target as VisualElement)?.GetFirstAncestorOfType<MaterialNodeView>();

            void Highlight(IEventHandler target, bool active)
            {
                var block = InterpolatorOf(View(target)?.node);
                if (block == null) return;
                canvas.Query<MaterialNodeView>().ForEach(v =>
                {
                    if (InterpolatorOf(v.node) == block)
                        v.EnableInClassList("whimshader-shader-graph-parameter-highlight", active);
                });
            }
            canvas.RegisterCallback<MouseEnterEvent>(e => { if (e.target is MaterialNodeView) Highlight(e.target, true); }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<MouseLeaveEvent>(e => { if (e.target is MaterialNodeView) Highlight(e.target, false); }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0 || e.target is not VisualElement target) return;
                var view = View(e.target);
                var block = InterpolatorOf(view?.node);
                if (block == null) return;
                if (view.node != block)
                {
                    if (e.clickCount == 2 && target.name != "connector" && target.name != "cap")
                    {
                        ShowInterpolator(block);
                        e.StopImmediatePropagation();
                    }
                    return;
                }
                // Only the label starts a reader drag. The socket and value field remain native.
                if (!Editable || target.name != "port-label") return;
                drag = block;
                start = e.position;
                pointer = e.pointerId;
                canvas.CapturePointer(pointer);
                e.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (drag == null || pointer != e.pointerId || (e.pressedButtons & 1) == 0 ||
                    ((Vector2)e.position - start).sqrMagnitude < 25) return;
                var block = drag;
                drag = null;
                canvas.ReleasePointer(pointer);
                var choice = ReaderChoice(block);
                if (choice != null) StartPaletteDrag(choice, block.customName, e.position);
                e.StopImmediatePropagation();
            });
            canvas.RegisterCallback<PointerUpEvent>(e =>
            {
                if (drag == null || e.pointerId != pointer) return;
                var block = drag;
                drag = null;
                canvas.ReleasePointer(pointer);
                var view = canvas.Query<MaterialNodeView>().Where(v => v.node == block).First();
                if (!e.actionKey && !e.shiftKey) canvas.ClearSelection();
                if (view != null) canvas.AddToSelection(view);
                e.StopImmediatePropagation();
            });
            canvas.RegisterCallback<PointerCaptureOutEvent>(e => { if (e.target == canvas && e.pointerId == pointer) drag = null; });
        }
    }
}
