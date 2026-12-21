using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph.Internal;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;
using Definition = DCFApixels.WhimShader.WhimShaderFunctionDiscovery.Definition;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimHlslBody
    {
        // A fragment has one draft, even when it produces several values. The
        // graph builder uses that identity to emit exactly one Custom Function.
        static Value[] Fragment(WhimFunctionDraft draft, Value[] args, Precision p)
        {
            WhimShaderFunctions.ValidatePorts(draft);
            return draft.ports.Where(port => port.direction == SlotType.Output)
                .Select(port => new Value(PortShape(port.type, p), "fragment", args, port: port.id, fragment: draft)).ToArray();
        }

        static string PortName(Shape shape) => shape.kind switch
        {
            Kind.Boolean => "Boolean",
            Kind.Matrix => $"Matrix{shape.width}x{shape.width}",
            Kind.Texture => shape.bare ? "Bare Texture2D" : "Texture2D",
            Kind.Sampler => shape.bare ? "Bare SamplerState" : "SamplerState",
            _ => shape.width == 1 ? "Float" : "Float" + shape.width
        };

        static void Port(WhimFunctionDraft draft, string name, Shape type, SlotType direction)
        {
            draft.ports.Add(new WhimFunctionPort { id = draft.ports.Count, name = name, type = PortName(type), direction = direction });
        }

        // The standard node has no equivalent for these pure intrinsics. Keep
        // just the call, so expressions on both sides still become graph nodes.
        bool TryIntrinsic(FunctionCallExpressionNode call, out Value result)
        {
            result = null;
            var name = call.Name.GetName();
            int count = name switch
            {
                "refract" or "faceforward" or "mad" or "lit" => 3,
                "ldexp" => 2,
                "isfinite" or "isnan" or "isinf" => 1,
                _ => 0
            };
            if (count == 0) return false;
            if (branchDepth != 0 || call.Arguments.Count != count) throw Error(call, $"Cannot isolate this {name} call.");
            var args = call.Arguments.Select(Expression).ToArray();
            if (args.Any(a => a.type.kind != Kind.Number) || count == 1 && !args[0].type.Scalar)
                throw Error(call, $"Unsupported signature for {name}.");
            var p = CommonPrecision(args);
            var type = count == 1 ? new Shape(1, p, Kind.Boolean) :
                new Shape(name == "lit" ? 4 : args.Max(a => a.type.width), p);
            string[] names = { "A", "B", "C" };
            var draft = new WhimFunctionDraft { title = name, ports = new(),
                code = $"Out = {name}({string.Join(", ", names.Take(count))});" };
            for (int i = 0; i < count; i++) Port(draft, names[i], args[i].type, SlotType.Input);
            Port(draft, "Out", type, SlotType.Output);
            result = Fragment(draft, args, p)[0];
            return true;
        }

        static bool CanKeepHelper(string code) =>
            !Regex.IsMatch(code, @"\b(discard|clip|abort|Interlocked\w*|ddx\w*|ddy\w*|fwidth|SAMPLE_TEXTURE2D|tex2D|Sample)\b");

        void SinCos(FunctionCallExpressionNode call)
        {
            if (branchDepth != 0 || call.Arguments.Count != 3 ||
                call.Arguments[1] is not IdentifierExpressionNode sin || call.Arguments[2] is not IdentifierExpressionNode cos ||
                sin.GetName() == cos.GetName()) throw Error(call, "Expected two distinct sincos output variables.");
            var angle = Expression(call.Arguments[0]);
            if (angle.type.kind != Kind.Number) throw Error(call, "Expected a numeric angle.");
            var draft = new WhimFunctionDraft { title = "sincos", code = "sincos(Angle, Sine, Cosine);", ports = new() };
            Port(draft, "Angle", angle.type, SlotType.Input);
            Port(draft, "Sine", angle.type, SlotType.Output);
            Port(draft, "Cosine", angle.type, SlotType.Output);
            var results = Fragment(draft, new[] { angle }, angle.type.precision);
            string[] outputs = { sin.GetName(), cos.GetName() };
            for (int i = 0; i < outputs.Length; i++)
            {
                string name = outputs[i];
                if (constants.Contains(name) || !types.TryGetValue(name, out var shape) ||
                    shape.kind != Kind.Number || shape.width != angle.type.width)
                    throw Error(call, $"Invalid sincos output '{name}'.");
                bindings[name] = ConvertTo(call, results[i], shape);
            }
        }

        static IEnumerable<HLSLSyntaxNode> Walk(HLSLSyntaxNode node)
        {
            yield return node;
            foreach (var child in node.Children)
                foreach (var inner in Walk(child)) yield return inner;
        }

        Value Execute(string code, Definition entry)
        {
            var statements = Statements(code);
            // Give the final return a typed destination so a guarded expression
            // or a region containing integer locals can end at a return.
            string resultName = null;
            if (entry != null && entry.ReturnType != "void" &&
                (statements.Any(IsInternal) || statements.LastOrDefault() is ReturnStatementNode terminal &&
                    Walk(terminal).Any(n => n is TernaryExpressionNode)))
            {
                if (statements.LastOrDefault() is not ReturnStatementNode { Expression: { } expr } last)
                    throw new FormatException($"Expected a final return in {entry.Name}.");
                resultName = "Result";
                while (types.ContainsKey(resultName) || code.Contains(resultName)) resultName += "_";
                types.Add(resultName, Declared(entry.ReturnType));
                code = code.Substring(0, last.Span.StartIndex) + resultName + " = " + expr.GetCodeInSourceText(code) + ";";
                statements = Statements(code);
            }
            for (int i = 0; i < statements.Count; i++)
            {
                var item = statements[i];
                if (item is ReturnStatementNode ret)
                {
                    if (entry == null || i != statements.Count - 1 || (ret.Expression == null) != (entry.ReturnType == "void"))
                        throw Error(ret, "Expected a single final return matching the entry signature.");
                    return ret.Expression == null ? null : ConvertTo(ret, Expression(ret.Expression), Declared(entry.ReturnType));
                }
                if (branchDepth == 0 && IsInternal(item))
                {
                    // Keep integer/array locals with all their uses. Never send them
                    // through a floating point port or split their lifetime in two.
                    int end = LastUse(statements, i);
                    Capture(code, statements.GetRange(i, end - i + 1), "HLSL Block");
                    i = end;
                }
                else if (branchDepth == 0 && item is ForStatementNode or WhileStatementNode or DoWhileStatementNode or SwitchStatementNode)
                    Capture(code, new[] { item }, item is SwitchStatementNode ? "HLSL Switch" : "HLSL Loop");
                else if (branchDepth == 0 && (item is IfStatementNode || Walk(item).Any(n => n is TernaryExpressionNode)))
                    TryConditional(code, item);
                else Statement(item);
            }
            if (resultName != null) return bindings[resultName];
            if (entry != null && entry.ReturnType != "void") throw new FormatException($"Expected a return in {entry.Name}.");
            return null;
        }

        void TryConditional(string code, StatementNode item)
        {
            // A native Branch evaluates both arms. If that would hoist a guarded
            // operation, preserve the entire conditional and its evaluation order.
            var trial = new WhimHlslBody(precision) { library = library };
            foreach (var p in types) trial.types.Add(p.Key, p.Value);
            foreach (var p in bindings) trial.bindings.Add(p.Key, p.Value);
            trial.constants.UnionWith(constants);
            try { trial.Statement(item); }
            catch (FormatException)
            {
                Capture(code, new[] { item }, "HLSL Condition");
                return;
            }
            foreach (var p in trial.types) types[p.Key] = p.Value;
            foreach (var p in trial.bindings) bindings[p.Key] = p.Value;
            constants.UnionWith(trial.constants);
        }

        static bool IsInternal(StatementNode node) => node is VariableDeclarationStatementNode d &&
            (d.Kind is NumericTypeNode { Kind: ScalarType.Int or ScalarType.Uint } ||
             d.Declarators.Any(v => v.ArrayRanks?.Count > 0));

        static int LastUse(List<StatementNode> statements, int start)
        {
            int end = start;
            for (int i = start; i <= end; i++)
            {
                if (!IsInternal(statements[i])) continue;
                var names = ((VariableDeclarationStatementNode)statements[i]).Declarators.Select(d => d.Name.Identifier).ToArray();
                for (int j = statements.Count - 1; j > end; j--)
                    if (Walk(statements[j]).OfType<IdentifierExpressionNode>().Any(id => names.Contains(id.GetName())))
                    { end = j; break; }
            }
            return end;
        }

        static bool Assigned(StatementNode statement, string name) => statement switch
        {
            ExpressionStatementNode { Expression: AssignmentExpressionNode { Operator: OperatorKind.Assignment,
                Left: IdentifierExpressionNode id } } => id.GetName() == name,
            BlockNode block => block.Statements.Any(s => Assigned(s, name)),
            IfStatementNode condition => Assigned(condition.Body, name) && Assigned(condition.ElseClause, name),
            _ => false
        };

        // Only statements with known effects may leave their original scope.
        // A call with a hidden out parameter, a discard, a stage-specific read
        // or an unknown global would make a guessed port list unsafe.
        static bool PureCall(string name) => name is
            "abs" or "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "atan2" or "sinh" or "cosh" or "tanh" or
            "ceil" or "floor" or "round" or "trunc" or "frac" or "sign" or "saturate" or "sqrt" or "rsqrt" or "rcp" or
            "log" or "log2" or "log10" or "exp" or "exp2" or "length" or "normalize" or "degrees" or "radians" or
            "min" or "max" or "dot" or "distance" or "cross" or "pow" or "step" or "fmod" or "reflect" or "refract" or
            "smoothstep" or "lerp" or "clamp" or "mad" or "mul" or "transpose" or "determinant" or "faceforward" or
            "isnan" or "isfinite" or "isinf" or "asuint" or "asint" or "asfloat" or "countbits" or "reversebits";

        void Capture(string source, IReadOnlyList<StatementNode> region, string title)
        {
            var nodes = region.SelectMany(Walk).ToList();
            var locals = new HashSet<string>(nodes.OfType<VariableDeclaratorNode>().Select(d => d.Name.Identifier));
            if (locals.Overlaps(types.Keys)) throw Error(region[0], "Shadowed locals cannot cross a Custom Function boundary.");
            var reads = new HashSet<string>();
            var writes = new HashSet<string>();
            var declared = new Dictionary<string, Shape>();
            foreach (var item in region.OfType<VariableDeclarationStatementNode>())
            {
                if (IsInternal(item)) continue;
                foreach (var d in item.Declarators)
                {
                    if (d.Initializer == null) throw Error(d, "Expected an initialized local at the HLSL boundary.");
                    declared.Add(d.Name.Identifier, Numeric(item.Kind));
                    if (item.Modifiers.Contains(BindingModifier.Const)) constants.Add(d.Name.Identifier);
                }
            }
            var names = new HashSet<HLSLSyntaxNode>();
            void Write(ExpressionNode target)
            {
                while (target is FieldAccessExpressionNode field) target = field.Target;
                if (target is ElementAccessExpressionNode element) target = element.Target;
                if (target is not IdentifierExpressionNode id) throw Error(target, "Unsupported HLSL write target.");
                string name = id.GetName();
                if (locals.Contains(name)) return;
                if (!types.TryGetValue(name, out var type) || type.Resource || constants.Contains(name))
                    throw Error(id, "Only local values can be changed by an isolated HLSL block.");
                writes.Add(name);
            }
            foreach (var node in nodes)
            {
                switch (node)
                {
                    case ReturnStatementNode or DiscardStatementNode or MethodCallExpressionNode or PreProcessorDirectiveNode:
                        throw Error(node, "Cannot move control flow, resource access or directives across a function boundary.");
                    case FunctionCallExpressionNode call:
                        if (HasHelper(call) || !PureCall(call.Name.GetName()))
                            throw Error(call, $"Cannot isolate a block calling {call.Name.GetName()}.");
                        names.Add(call.Name);
                        break;
                    case AssignmentExpressionNode assignment: Write(assignment.Left); break;
                    case PrefixUnaryExpressionNode { Operator: OperatorKind.Increment or OperatorKind.Decrement } pre:
                        Write(pre.Expression); break;
                    case PostfixUnaryExpressionNode post: Write(post.Expression); break;
                    case IdentifierExpressionNode id when !names.Contains(id) && !locals.Contains(id.GetName()):
                        if (!types.ContainsKey(id.GetName())) throw Error(id, $"Unknown dependency {id.GetName()}.");
                        reads.Add(id.GetName());
                        break;
                }
            }

            var draft = new WhimFunctionDraft { title = title, ports = new() };
            var args = new List<Value>();
            var destinations = new List<string>();
            var reserved = new HashSet<string>(types.Keys);
            reserved.UnionWith(locals);
            string Unique(string name) { while (!reserved.Add(name)) name += "_"; return name; }
            var body = new StringBuilder();
            foreach (var name in types.Keys.Where(reads.Contains))
            {
                if (!bindings.TryGetValue(name, out var value))
                {
                    if (writes.Contains(name) && region.Any(s => Assigned(s, name))) continue;
                    throw Error(region[0], $"Unassigned value '{name}' in HLSL block.");
                }
                if (Incomplete(value)) throw Error(region[0], $"Cannot pass incomplete value '{name}'.");
                string input = writes.Contains(name) ? Unique(name + "In") : name;
                Port(draft, input, value.type, SlotType.Input);
                args.Add(value);
                if (input != name) body.AppendLine($"{name} = {input};");
            }
            foreach (var name in types.Keys.Where(writes.Contains))
            {
                Port(draft, name, types[name], SlotType.Output);
                destinations.Add(name);
            }
            int start = region[0].Span.StartIndex;
            body.Append(source, start, region[region.Count - 1].Span.EndIndex - start);
            foreach (var local in declared)
            {
                types.Add(local.Key, local.Value);
                string output = Unique(local.Key + "Out");
                Port(draft, output, local.Value, SlotType.Output);
                body.Append($"\n{output} = {local.Key};");
                destinations.Add(local.Key);
            }
            if (destinations.Count == 0) throw Error(region[0], "The HLSL block has no transferable outputs.");
            draft.code = body.ToString();
            var results = Fragment(draft, args.ToArray(), precision);
            for (int i = 0; i < destinations.Count; i++)
                bindings[destinations[i]] = ConvertTo(region[0], results[i], types[destinations[i]]);
        }
    }
}
