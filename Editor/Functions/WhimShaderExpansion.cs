using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.Rendering;
using UnityEngine;
using Value = DCFApixels.WhimShader.WhimHlslBody.Value;
using Kind = DCFApixels.WhimShader.WhimHlslBody.Kind;
using Shape = DCFApixels.WhimShader.WhimHlslBody.Shape;

namespace DCFApixels.WhimShader
{
    // Always operate on a disposable GraphData. Even a failed native type or stage
    // check must leave the applied function, editor draft and all live wires intact.
    internal sealed class WhimShaderExpansion
    {
        const int NodeLimit = 96;
        readonly GraphData graph;
        readonly WhimShaderCustomFunctionNode source;
        readonly GroupData group;
        readonly Dictionary<Value, MaterialSlot> built = new();
        readonly Dictionary<WhimFunctionDraft, WhimShaderCustomFunctionNode> fragments = new();
        readonly Dictionary<Value, AbstractMaterialNode> splits = new();
        readonly HashSet<string> created = new();
        readonly List<IEdge> connections = new();

        WhimShaderExpansion(GraphData graph, WhimShaderCustomFunctionNode source)
        {
            this.graph = graph;
            this.source = source;
            group = source.group ?? new GroupData(source.appliedTitle, source.drawState.position.position);
            if (source.group == null) graph.CreateGroup(group);
        }

        internal static GraphData Prepare(WhimShaderCustomFunctionNode original,
            IReadOnlyDictionary<string, WhimShaderArrangement.Geometry> measured = null)
        {
            var draft = original.draft;
            if (draft.DisplayTitle != original.appliedTitle || draft.ports.Count != original.GetSlots<MaterialSlot>().Count() ||
                draft.ports.Any(p => !Matches(original, p)))
                throw new FormatException("Compile your function and port edits before expanding.");

            var effective = original.graphPrecision == GraphPrecision.Graph ? original.owner.graphDefaultPrecision : original.graphPrecision;
            var precision = effective switch
            {
                GraphPrecision.Half => Precision.Half, GraphPrecision.Single => Precision.Single, _ => Precision.Graph
            };
            var program = WhimHlslBody.Expand(original, precision);
            var graph = WhimShaderApi.Clone(original.owner);
            try
            {
                var source = (WhimShaderCustomFunctionNode)graph.GetNodeFromId(original.objectId);
                var expansion = new WhimShaderExpansion(graph, source);
                expansion.Build(program);
                WhimShaderArrangement.Arrange(graph, expansion.created, measured);
                return graph;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(graph.owner);
                throw;
            }
        }

        internal static bool Matches(WhimShaderCustomFunctionNode node, WhimFunctionPort p)
        {
            var slot = node.FindSlot<MaterialSlot>(p.id);
            return slot != null && slot.slotType == p.direction && slot.shaderOutputName == p.name &&
                slot.bareResource == p.type.StartsWith("Bare ", StringComparison.Ordinal) &&
                slot.concreteValueType == WhimShaderFunctions.CreateSlot(p).concreteValueType;
        }

        void Build(WhimHlslBody body)
        {
            var outputs = new Dictionary<int, MaterialSlot>();
            foreach (var pair in body.outputs)
            {
                var result = Resolve(pair.Value);
                // A straight pass-through should still leave an editable node in the group.
                if (!created.Contains(result.owner.objectId))
                    result = PassThrough(result, pair.Value.type);
                outputs.Add(pair.Key, result);
            }
            // Preserve wires and defaults even for inputs not read by this body.
            foreach (var value in body.inputs.Values)
                if (!built.ContainsKey(value))
                {
                    var input = Resolve(value);
                    if (!created.Contains(input.owner.objectId))
                        PassThrough(input, value.type);
                }

            foreach (var edge in graph.GetEdges(source).Where(e => e.outputSlot.node == source).ToArray())
                Connect(outputs[edge.outputSlot.slotId], edge.inputSlot.slot);

            var metadata = graph.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault();
            if (metadata != null)
            {
                var preview = metadata.previews.FirstOrDefault(p => p?.nodeId == source.objectId);
                if (preview == null || !outputs.TryGetValue(preview.settings.outputSlotId, out var primary))
                    primary = outputs.First().Value;
                foreach (var alias in metadata.authoringNames.Where(a => a.nodeId == source.objectId))
                    alias.nodeId = primary.owner.objectId;
                if (preview != null)
                {
                    preview.nodeId = primary.owner.objectId;
                    preview.settings.outputSlotId = primary.id;
                }
            }
            graph.RemoveElements(new[] { source }, graph.GetEdges(source).ToArray(), Array.Empty<GroupData>(), Array.Empty<StickyNoteData>());
            graph.ValidateGraph();
            if (graph.messageManager.HasSeverity(_ => true, ShaderCompilerMessageSeverity.Error))
                throw new FormatException(string.Join("\n", graph.messageManager.ErrorStrings(_ => true)));
            if (connections.Any(e => !graph.GetEdges(e.inputSlot).Any(w => w.outputSlot.Equals(e.outputSlot))))
                throw new FormatException("Shader Graph rejected a connection during validation.");
        }

        MaterialSlot Resolve(Value value)
        {
            if (built.TryGetValue(value, out var saved)) return saved;
            MaterialSlot result;
            var type = value.type;
            switch (value.op)
            {
                case "fragment":
                    if (!fragments.TryGetValue(value.fragment, out var function))
                    {
                        function = new WhimShaderCustomFunctionNode { codeExpanded = false };
                        function.ApplyUnchecked(value.fragment);
                        Add(function, type.precision);
                        var ports = value.fragment.ports.Where(p => p.direction == SlotType.Input).ToArray();
                        for (int i = 0; i < ports.Length; i++)
                            Connect(Resolve(value.args[i]), function.FindInputSlot<MaterialSlot>(ports[i].id));
                        fragments.Add(value.fragment, function);
                    }
                    result = function.FindOutputSlot<MaterialSlot>(value.port);
                    break;
                case "input":
                    result = Input(value);
                    break;
                case "literal":
                    result = Vector(1, type.precision, new Vector4(value.number, 0, 0, 0));
                    break;
                case "bool":
                    result = Boolean(value.number != 0);
                    break;
                case "cast":
                    result = Identity(Resolve(value.args[0]), type.width, type.precision);
                    break;
                case "swizzle":
                    result = value.mask.Length == 1 ? Split(value.args[0], "xyzw".IndexOf(value.mask[0]))
                        : Mask(Resolve(value.args[0]), value.mask, type.precision);
                    break;
                case "row":
                    result = Split(value.args[0], (int)value.number);
                    break;
                case "sample":
                    result = Sample(value);
                    break;
                case "blit":
                    var blit = Add(new WhimBlitSourceNode { filter = value.mask == "WhimBlitPoint" ?
                        WhimBlitSourceNode.Filter.Point : WhimBlitSourceNode.Filter.Linear }, type.precision);
                    Connect(Resolve(value.args[0]), blit.FindInputSlot<MaterialSlot>(WhimBlitSourceNode.UV));
                    result = blit.FindOutputSlot<MaterialSlot>(WhimBlitSourceNode.RGBA);
                    break;
                case "matrix":
                case "combine":
                case "vector":
                    result = Assemble(value);
                    break;
                default:
                    var args = value.args.Select(Resolve).ToArray();
                    var node = Add(value.op == "compare" ? Comparison(value.mask) : MathNode(value.op), type.precision);
                    var inputs = node.GetInputSlots<MaterialSlot>().OrderBy(s => s.id).ToArray();
                    if (inputs.Length != args.Length) throw new FormatException($"Unexpected port count on {node.name}.");
                    for (int i = 0; i < args.Length; i++) Connect(args[i], inputs[i]);
                    result = node.GetOutputSlots<MaterialSlot>().Single();
                    break;
            }
            if (!MatchesType(result, type)) throw new FormatException($"Shader Graph changed the result type of {value.op} to {result.concreteValueType}.");
            built.Add(value, result);
            return result;
        }

        static bool MatchesType(MaterialSlot slot, Shape type) => type.kind switch
        {
            Kind.Boolean => slot.concreteValueType == ConcreteSlotValueType.Boolean,
            Kind.Texture => slot.concreteValueType == ConcreteSlotValueType.Texture2D,
            Kind.Sampler => slot.concreteValueType == ConcreteSlotValueType.SamplerState,
            Kind.Matrix => slot.concreteValueType == (type.width switch
            {
                2 => ConcreteSlotValueType.Matrix2, 3 => ConcreteSlotValueType.Matrix3, _ => ConcreteSlotValueType.Matrix4
            }),
            _ => Width(slot) == type.width
        };

        MaterialSlot Split(Value input, int channel)
        {
            if (!splits.TryGetValue(input, out var split))
            {
                var upstream = Resolve(input);
                if (upstream.owner is WhimShaderRawSampleNode)
                    return upstream.owner.FindOutputSlot<MaterialSlot>(SampleTexture2DNode.OutputSlotRId + channel);
                split = Add(input.type.kind == Kind.Matrix ? new MatrixSplitNode() : new SplitNode(), input.type.precision);
                Connect(upstream, split.FindInputSlot<MaterialSlot>(0));
                splits.Add(input, split);
            }
            return split.FindOutputSlot<MaterialSlot>(channel + 1);
        }

        MaterialSlot Assemble(Value value)
        {
            int n = value.type.width;
            bool matrix = value.op == "matrix", combine = value.op == "combine";
            var node = Add(matrix ? new MatrixConstructionNode() : combine ? new CombineNode() : NewVector(n), value.type.precision);
            for (int i = 0; i < n; i++)
            {
                var arg = value.args[i];
                var input = node.FindInputSlot<MaterialSlot>(i + (matrix || combine ? 0 : 1));
                if (arg.op == "literal" && input is Vector1MaterialSlot scalar) scalar.value = arg.number;
                else Connect(Resolve(arg), input);
            }
            // Matrix Construction and Combine both expose the widest output first.
            int output = matrix || combine ? n switch { 4 => 4, 3 => 5, 2 => 6, _ => throw new ArgumentOutOfRangeException() } : 0;
            return node.FindOutputSlot<MaterialSlot>(output);
        }

        MaterialSlot Sample(Value value)
        {
            bool lod = value.args.Length == 4;
            var node = Add(new WhimShaderRawSampleNode
            {
                name = lod ? "Sample Texture 2D LOD (Raw)" : "Sample Texture 2D (Raw)",
                transformUV = value.mask == "transform",
                mipSamplingMode = lod ? Texture2DMipSamplingMode.LOD : Texture2DMipSamplingMode.Standard
            }, value.type.precision);
            void Wire(int index, int slot) => Connect(Resolve(value.args[index]), node.FindInputSlot<MaterialSlot>(slot));
            Wire(0, SampleTexture2DNode.TextureInputId);
            if (value.args[1] != value.args[0]) Wire(1, SampleTexture2DNode.SamplerInput);
            Wire(2, SampleTexture2DNode.UVInput);
            if (lod) Wire(3, SampleTexture2DNode.LodInput);
            return node.FindOutputSlot<MaterialSlot>(SampleTexture2DNode.OutputSlotRGBAId);
        }

        MaterialSlot Boolean(bool value) =>
            Add(new BooleanNode { m_Value = value }, Precision.Inherit).FindOutputSlot<MaterialSlot>(BooleanNode.OutputSlotId);

        MaterialSlot Matrix(Matrix4x4 matrix, int width, Precision p)
        {
            var a = matrix.GetRow(0);
            var b = matrix.GetRow(1);
            var c = matrix.GetRow(2);
            AbstractMaterialNode node = width switch
            {
                2 => new Matrix2Node { row0 = a, row1 = b },
                3 => new Matrix3Node { row0 = a, row1 = b, row2 = c },
                _ => new Matrix4Node { row0 = a, row1 = b, row2 = c, row3 = matrix.GetRow(3) }
            };
            return Add(node, p).FindOutputSlot<MaterialSlot>(0);
        }

        static int Width(MaterialSlot slot) => slot.concreteValueType switch
        {
            ConcreteSlotValueType.Vector1 => 1, ConcreteSlotValueType.Vector2 => 2,
            ConcreteSlotValueType.Vector3 => 3, ConcreteSlotValueType.Vector4 => 4,
            _ => throw new FormatException($"Unsupported source type {slot.concreteValueType}.")
        };

        MaterialSlot Input(Value value)
        {
            var slot = source.FindInputSlot<MaterialSlot>(value.port);
            int width = value.type.width;
            var p = value.type.precision;
            var wire = graph.GetEdges(slot.slotReference).SingleOrDefault();
            if (wire == null)
            {
                if (slot is BooleanMaterialSlot boolean) return Boolean(boolean.value);
                if (slot is Matrix2MaterialSlot m2) return Matrix(m2.value, width, p);
                if (slot is Matrix3MaterialSlot m3) return Matrix(m3.value, width, p);
                if (slot is Matrix4MaterialSlot m4) return Matrix(m4.value, width, p);
                if (slot is Texture2DInputMaterialSlot texture)
                    return Add(new Texture2DAssetNode { texture = texture.texture }, p).FindOutputSlot<MaterialSlot>(0);
                if (slot is SamplerStateMaterialSlot)
                    return Add(new SamplerStateNode(), p).FindOutputSlot<MaterialSlot>(0);
                Vector4 data = slot switch
                {
                    Vector1MaterialSlot x => new Vector4(x.value, 0, 0, 0), Vector2MaterialSlot xy => xy.value,
                    Vector3MaterialSlot xyz => xyz.value, Vector4MaterialSlot xyzw => xyzw.value,
                    _ => throw new FormatException($"Unsupported default for {slot.displayName}.")
                };
                return Vector(width, p, data);
            }
            var input = wire.outputSlot.slot;
            if (value.type.kind != Kind.Number)
            {
                if (MatchesType(input, value.type)) return input;
                throw new FormatException($"Input {slot.displayName} requires an explicit conversion.");
            }
            int size = Width(input);
            if (size == width && (input.owner.graphPrecision == source.graphPrecision ||
                !graph.isSubGraph && input.owner.concretePrecision == source.concretePrecision)) return input;
            // SG 17.7 GenerationUtils.AdaptNodeOutput replicates scalars, truncates
            // longer vectors and pads shorter vectors with z=0, w=1.
            if (size == 1 && width > 1) return Mask(input, new string('x', width), p);
            if (size >= width) return Identity(input, width, p);
            var output = Vector(width, p, new Vector4(0, 0, 0, 1));
            for (int i = 0; i < size; i++)
                Connect(Mask(input, "xyzw"[i].ToString(), p), output.owner.FindInputSlot<MaterialSlot>(i + 1));
            return output;
        }

        MaterialSlot PassThrough(MaterialSlot input, Shape type)
        {
            if (type.kind == Kind.Number) return Identity(input, type.width, type.precision);
            var route = WhimShaderRerouteNode.ForPort(input);
            Add(route, type.precision);
            Connect(input, route.In);
            return route.Out;
        }

        MaterialSlot Identity(MaterialSlot input, int width, Precision p)
        {
            if (width > 1) return Mask(input, "xyzw".Substring(0, width), p);
            var scalar = Add(new Vector1Node(), p);
            Connect(input, scalar.FindInputSlot<MaterialSlot>(Vector1Node.InputSlotXId));
            return scalar.FindOutputSlot<MaterialSlot>(Vector1Node.OutputSlotId);
        }

        MaterialSlot Mask(MaterialSlot input, string mask, Precision p)
        {
            var node = Add(new SwizzleNode { maskInput = mask }, p);
            Connect(input, node.FindInputSlot<MaterialSlot>(0));
            return node.FindOutputSlot<MaterialSlot>(1);
        }

        static AbstractMaterialNode NewVector(int width) => width switch
        {
            1 => new Vector1Node(), 2 => new Vector2Node(), 3 => new Vector3Node(), 4 => new Vector4Node(),
            _ => throw new ArgumentOutOfRangeException(nameof(width))
        };

        MaterialSlot Vector(int width, Precision p, Vector4 values)
        {
            var node = Add(NewVector(width), p);
            for (int i = 0; i < width; i++) node.FindInputSlot<Vector1MaterialSlot>(i + 1).value = values[i];
            return node.FindOutputSlot<MaterialSlot>(0);
        }

        AbstractMaterialNode Add(AbstractMaterialNode node, Precision p)
        {
            if (created.Count >= NodeLimit) throw new FormatException($"Expansion exceeds {NodeLimit} nodes.");
            node.group = group;
            node.previewExpanded = false;
            if (node.canSetPrecision) node.precision = p;
            node.drawState = source.drawState;
            WhimShaderStages.Prepare(node);
            graph.AddNode(node, false);
            created.Add(node.objectId);
            return node;
        }

        void Connect(MaterialSlot output, MaterialSlot input)
        {
            if (!output.IsCompatibleWith(input) || !WhimShaderStages.Compatible(output, input))
                throw new FormatException($"Unsupported type or stage between {output.owner.name} and {input.owner.name}.");
            var edge = graph.Connect(output.slotReference, input.slotReference);
            if (edge == null) throw new FormatException($"Unable to connect {output.owner.name} to {input.owner.name}.");
            connections.Add(edge);
        }

        static ComparisonNode Comparison(string op) => new()
        {
            comparisonType = op switch
            {
                "Equals" => ComparisonType.Equal, "NotEquals" => ComparisonType.NotEqual,
                "LessThan" => ComparisonType.Less, "LessThanOrEquals" => ComparisonType.LessOrEqual,
                "GreaterThan" => ComparisonType.Greater, "GreaterThanOrEquals" => ComparisonType.GreaterOrEqual,
                _ => throw new FormatException($"Unknown comparison '{op}'.")
            }
        };

        static AbstractMaterialNode MathNode(string name) => name switch
        {
            "&&" => new AndNode(), "||" => new OrNode(), "!" => new NotNode(), "branch" => new BranchNode(),
            "transpose" => new MatrixTransposeNode(), "determinant" => new MatrixDeterminantNode(), "mul" => new MultiplyNode(),
            "+" => new AddNode(), "-" => new SubtractNode(), "*" => new MultiplyNode(), "/" => new DivideNode(),
            "negate" => new NegateNode(), "oneMinus" => new OneMinusNode(), "abs" => new AbsoluteNode(),
            "min" => new MinimumNode(), "max" => new MaximumNode(), "clamp" => new ClampNode(),
            "saturate" => new SaturateNode(), "sign" => new SignNode(), "frac" => new FractionNode(),
            "floor" => new FloorNode(), "ceil" => new CeilingNode(), "round" => new RoundNode(),
            "trunc" => new TruncateNode(), "fmod" => new ModuloNode(), "pow" => new PowerNode(),
            "sqrt" => new SquareRootNode(), "rsqrt" => new ReciprocalSquareRootNode(),
            "rcp" => new ReciprocalNode { reciprocalMethod = ReciprocalMethod.Fast },
            "exp" => new ExponentialNode(), "exp2" => new ExponentialNode { exponentialBase = ExponentialBase.Base2 },
            "log" => new LogNode(), "log2" => new LogNode { logBase = LogBase.Base2 },
            "log10" => new LogNode { logBase = LogBase.Base10 },
            "sin" => new SineNode(), "cos" => new CosineNode(), "tan" => new TangentNode(),
            "asin" => new ArcsineNode(), "acos" => new ArccosineNode(), "atan" => new ArctangentNode(),
            "atan2" => new Arctangent2Node(), "sinh" => new HyperbolicSineNode(),
            "cosh" => new HyperbolicCosineNode(), "tanh" => new HyperbolicTangentNode(),
            "degrees" => new RadiansToDegreesNode(), "radians" => new DegreesToRadiansNode(),
            "distance" => new DistanceNode(), "dot" => new DotProductNode(), "cross" => new CrossProductNode(),
            "length" => new LengthNode(), "normalize" => new NormalizeNode(), "reflect" => new ReflectionNode(),
            "lerp" => new LerpNode(), "step" => new StepNode(), "smoothstep" => new SmoothstepNode(),
            "ddx" => new DDXNode(), "ddy" => new DDYNode(), "fwidth" => new DDXYNode(),
            _ => throw new FormatException($"No node for '{name}'.")
        };
    }
}
