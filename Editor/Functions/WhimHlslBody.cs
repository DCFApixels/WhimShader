using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph.Internal;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.Common;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL.PreProcessor;

namespace DCFApixels.WhimShader
{
    // Bindings change on assignment, values never do. Two reads
    // of a local point at the same calculation, even after a later reassignment.
    internal sealed partial class WhimHlslBody
    {
        internal enum Kind { Number, Boolean, Matrix, Texture, Sampler }

        internal readonly struct Shape
        {
            internal readonly int width;
            internal readonly Precision precision;
            internal readonly Kind kind;
            internal readonly bool bare;
            internal Shape(int width, Precision precision, Kind kind = Kind.Number, bool bare = false)
            {
                this.width = width; this.precision = precision; this.kind = kind; this.bare = bare;
            }
            internal bool Scalar => kind == Kind.Number && width == 1;
            internal bool Resource => kind is Kind.Texture or Kind.Sampler;
        }

        internal sealed class Value
        {
            internal readonly Shape type;
            internal readonly string op;
            internal readonly Value[] args;
            internal readonly string mask;
            internal readonly float number;
            internal readonly int port;
            internal readonly bool integer;
            internal readonly WhimFunctionDraft fragment;
            internal Value(Shape type, string op, Value[] args = null, string mask = null, float number = 0,
                int port = -1, bool integer = false, WhimFunctionDraft fragment = null)
            {
                this.type = type; this.op = op; this.args = args ?? Array.Empty<Value>();
                this.mask = mask; this.number = number; this.port = port; this.integer = integer;
                this.fragment = fragment;
            }
        }

        internal readonly Dictionary<int, Value> inputs = new();
        internal readonly Dictionary<int, Value> outputs = new();
        readonly Dictionary<string, Shape> types = new(StringComparer.Ordinal);
        readonly Dictionary<string, Value> bindings = new(StringComparer.Ordinal);
        readonly HashSet<string> constants = new(StringComparer.Ordinal);
        readonly Precision precision;

        WhimHlslBody(Precision precision) { this.precision = precision; }

        internal static WhimHlslBody Parse(WhimFunctionDraft draft, Precision precision)
        {
            if (draft.mode != WhimFunctionSource.Body) throw new FormatException("Expand to Nodes requires Body mode.");
            WhimShaderFunctions.Validate(draft);
            var program = WithPorts(draft, precision);
            foreach (var statement in Statements(draft.code)) program.Statement(statement);
            program.Finish(draft);
            return program;
        }

        static Shape PortShape(string type, Precision precision) => type switch
        {
            "Float" => new Shape(1, precision),
            "Float2" or "Float3" or "Float4" => new Shape(type[5] - '0', precision),
            "Boolean" => new Shape(1, precision, Kind.Boolean),
            "Matrix2x2" or "Matrix3x3" or "Matrix4x4" => new Shape(type[6] - '0', precision, Kind.Matrix),
            "Texture2D" or "Bare Texture2D" => new Shape(1, precision, Kind.Texture, type == "Bare Texture2D"),
            "SamplerState" or "Bare SamplerState" => new Shape(1, precision, Kind.Sampler, type == "Bare SamplerState"),
            _ => throw new FormatException($"Unsupported port type {type}.")
        };

        static WhimHlslBody WithPorts(WhimFunctionDraft draft, Precision precision)
        {
            var program = new WhimHlslBody(precision);
            foreach (var p in draft.ports)
            {
                var type = PortShape(p.type, precision);
                if (type.Resource && p.direction != SlotType.Input)
                    throw new FormatException($"Resource output {p.name} cannot be expanded.");
                program.types.Add(p.name, type);
                if (p.direction == SlotType.Input)
                {
                    var input = new Value(type, "input", port: p.id);
                    program.inputs.Add(p.id, input);
                    program.bindings.Add(p.name, input);
                }
            }
            return program;
        }

        void Finish(WhimFunctionDraft draft)
        {
            foreach (var p in draft.ports.Where(p => p.direction == SlotType.Output))
            {
                if (!bindings.TryGetValue(p.name, out var result) || Incomplete(result))
                    throw new FormatException($"Output {p.name} must be assigned on every path, including all components.");
                outputs.Add(p.id, result);
            }
        }

        static List<StatementNode> Statements(string code)
        {
            if (code.Length > 16384) throw new FormatException("Body exceeds 16 KiB of text.");
            // The placeholder has the same length as min16float. Preserve source
            // locations and distinguish it from an explicit float or half.
            if (code.Contains("min16float")) throw new FormatException("Use half or float instead of min16float.");
            var config = new HLSLParserConfig { PreProcessorMode = PreProcessorMode.DoNothing };
            var tokens = HLSLLexer.Lex(code.Replace("$precision", "min16float"), "", "Body", false, out var errors);
            if (errors.Count != 0) throw new FormatException(errors[0].ToString());
            // Bound recursive parser input *before* building the syntax tree.
            int length = 0, depth = 0, braces = 0;
            if (tokens.Count > 1024) throw new FormatException("Body exceeds the 1024 token expansion limit.");
            foreach (var token in tokens)
            {
                if (token.Kind == TokenKind.SemiToken) length = 0;
                if (token.Kind == TokenKind.OpenParenToken) depth++;
                if (token.Kind == TokenKind.CloseParenToken) depth--;
                if (token.Kind == TokenKind.OpenBraceToken) braces++;
                if (token.Kind == TokenKind.CloseBraceToken) braces--;
                if (++length > 160 || depth > 24 || depth < 0 || braces < 0 || braces > 12)
                    throw new FormatException($"Line {token.Span.Start.Line} has excessive nesting or an unbalanced expression.");
                if (token.Span.StartIndex < code.Length && code[token.Span.StartIndex] == '#')
                    throw new FormatException($"Line {token.Span.Start.Line} contains a preprocessor directive.");
            }
            if (depth != 0 || braces != 0) throw new FormatException("Unbalanced parentheses or braces.");
            var statements = HLSLParser.ParseStatements(tokens, config, out errors, out _);
            if (errors.Count != 0) throw new FormatException(errors[0].ToString());
            return statements;
        }

        static FormatException Error(HLSLSyntaxNode at, string message) =>
            new(at == null ? message : $"HLSL line {at.Span.Start.Line}, column {at.Span.Start.Column}: {message}");

        Shape Numeric(TypeNode type)
        {
            if (type is ScalarTypeNode { Kind: ScalarType.Bool }) return new Shape(1, precision, Kind.Boolean);
            int width = type switch
            {
                ScalarTypeNode => 1, VectorTypeNode vector => vector.Dimension,
                MatrixTypeNode matrix when matrix.FirstDimension == matrix.SecondDimension && matrix.FirstDimension >= 2 => matrix.FirstDimension,
                _ => 0
            };
            if (width < 1 || width > 4) throw Error(type, "Expected a scalar, vector or square matrix of size 2–4.");
            return new Shape(width, ((NumericTypeNode)type).Kind switch
            {
                ScalarType.Float => Precision.Single, ScalarType.Half => Precision.Half,
                ScalarType.Min16Float => precision,
                _ => throw Error(type, "Expected float, half or $precision.")
            }, type is MatrixTypeNode ? Kind.Matrix : Kind.Number);
        }

        Value Read(IdentifierExpressionNode id, bool component = false)
        {
            string name = id.GetName();
            if (!bindings.TryGetValue(name, out var result) || !component && Incomplete(result))
                throw Error(id, $"Unknown or unassigned value '{name}'.");
            return result;
        }

        void Statement(StatementNode statement)
        {
            if (statement.Attributes?.Count > 0) throw Error(statement, "Statement attributes cannot be expanded.");
            if (statement is EmptyStatementNode) return;
            if (statement is IfStatementNode condition) { Conditional(condition); return; }
            if (statement is BlockNode block) { Scope(block); return; }
            if (statement is ExpressionStatementNode { Expression: FunctionCallExpressionNode call })
            {
                if (HasHelper(call)) { InvokeHelper(call, true); return; }
                if (library != null && call.Name.GetName() == "sincos") { SinCos(call); return; }
            }
            if (statement is VariableDeclarationStatementNode declaration)
            {
                var type = Numeric(declaration.Kind);
                if (declaration.Modifiers.Any(m => m != BindingModifier.Const))
                    throw Error(statement, "Unsupported declaration modifier.");
                foreach (var variable in declaration.Declarators)
                {
                    string name = variable.Name.Identifier;
                    if (variable.ArrayRanks?.Count > 0 || variable.Annotations?.Count > 0 || variable.Qualifiers?.Count > 0)
                        throw Error(variable, "Arrays and annotated declarations cannot be expanded.");
                    if (!types.TryAdd(name, type)) throw Error(variable, $"Duplicate name '{name}'.");
                    if (declaration.Modifiers.Contains(BindingModifier.Const)) constants.Add(name);
                    if (variable.Initializer is ValueInitializerNode init)
                        bindings[name] = ConvertTo(init, Expression(init.Expression), type);
                    else if (variable.Initializer != null || constants.Contains(name)) throw Error(variable, "Expected an initializer.");
                }
                return;
            }
            if (statement is not ExpressionStatementNode { Expression: AssignmentExpressionNode assignment })
                throw Error(statement, "Expected a declaration, assignment or simple if/else.");
            if (assignment.Left is FieldAccessExpressionNode { Target: IdentifierExpressionNode targetId } field)
            {
                WriteComponents(assignment, targetId, field.Name.Identifier);
                return;
            }
            if (assignment.Left is not IdentifierExpressionNode id)
                throw Error(statement, "Expected a variable or component assignment.");
            string target = id.GetName();
            if (!types.TryGetValue(target, out var declared) || constants.Contains(target))
                throw Error(id, $"Cannot assign to '{target}'.");
            var value = Expression(assignment.Right);
            if (assignment.Operator != OperatorKind.Assignment)
                value = Binary(assignment, assignment.Operator, Read(id), value);
            bindings[target] = ConvertTo(assignment, value, declared);
        }

        Value Expression(ExpressionNode node)
        {
            switch (node)
            {
                case IdentifierExpressionNode id: return Read(id);
                case LiteralExpressionNode literal:
                    if (literal.Kind == LiteralKind.Boolean)
                        return new Value(new Shape(1, precision, Kind.Boolean), "bool", number: literal.Lexeme == "true" ? 1 : 0);
                    string text = literal.Lexeme.TrimEnd('f', 'F', 'h', 'H');
                    if (literal.Kind is not (LiteralKind.Float or LiteralKind.Integer) ||
                        !float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) ||
                        !float.IsFinite(number) || literal.Kind == LiteralKind.Integer && (number > 16777216 || text.Length > 1 && text[0] == '0'))
                        throw Error(literal, "Expected a finite decimal literal.");
                    return new Value(new Shape(1, literal.Lexeme.EndsWith("h", StringComparison.OrdinalIgnoreCase) ? Precision.Half : Precision.Single),
                        "literal", number: number, integer: literal.Kind == LiteralKind.Integer);
                case PrefixUnaryExpressionNode unary:
                    var input = Expression(unary.Expression);
                    if (unary.Operator == OperatorKind.Not) return new Value(new Shape(1, precision, Kind.Boolean), "!", new[] { Predicate(unary, input) });
                    if (input.type.kind != Kind.Number) throw Error(node, "Unary sign requires a number.");
                    if (unary.Operator == OperatorKind.Plus) return input;
                    if (unary.Operator != OperatorKind.Minus) throw Error(node, "Unsupported unary operator.");
                    if (input.op == "literal") return new Value(input.type, "literal", number: -input.number, integer: input.integer);
                    return new Value(input.type, "negate", new[] { input }, integer: input.integer);
                case BinaryExpressionNode binary:
                    var left = Expression(binary.Left);
                    var right = binary.Operator is OperatorKind.LogicalAnd or OperatorKind.LogicalOr
                        ? ConditionalExpression(binary.Right) : Expression(binary.Right);
                    return Binary(node, binary.Operator, left, right);
                case TernaryExpressionNode select:
                    return Select(node, Predicate(node, Expression(select.Condition)),
                        ConditionalExpression(select.TrueCase), ConditionalExpression(select.FalseCase));
                case FunctionCallExpressionNode call:
                    if (call.Name.GetName() is "SAMPLE_TEXTURE2D" or "SAMPLE_TEXTURE2D_LOD") return Sample(call);
                    if (HasHelper(call)) return InvokeHelper(call, false);
                    if (library != null && TryIntrinsic(call, out var preserved)) return preserved;
                    return Call(call, call.Name.GetName(), call.Arguments.Select(Expression).ToArray());
                case NumericConstructorCallExpressionNode ctor:
                    return Construct(ctor, Numeric(ctor.Kind), ctor.Arguments.Select(Expression).ToArray());
                case CastExpressionNode cast when !(cast.ArrayRanks?.Count > 0):
                    return ConvertTo(node, Expression(cast.Expression), Numeric(cast.Kind));
                case FieldAccessExpressionNode field:
                    return Swizzle(field, field.Target is IdentifierExpressionNode target ? Read(target, true) : Expression(field.Target), field.Name.Identifier);
                case ElementAccessExpressionNode element:
                    return MatrixRow(element);
                default: throw Error(node, "Unsupported expression. Keep this calculation in Custom Function.");
            }
        }

        static Value Swizzle(HLSLSyntaxNode at, Value source, string mask)
        {
            mask = Channels(at, source.type, mask);
            if (source.op == "swizzle")
                return Swizzle(at, source.args[0], new string(mask.Select(c => source.mask["xyzw".IndexOf(c)]).ToArray()));
            if (source.op == "combine")
            {
                var parts = mask.Select(c => source.args["xyzw".IndexOf(c)]).ToArray();
                if (parts.Any(v => v == null)) throw Error(at, "Read from an unassigned component.");
                if (parts.Length == 1) return parts[0];
                // Only materialise the requested channels of a partially written local.
                if (Incomplete(source))
                    return new Value(new Shape(parts.Length, source.type.precision), "combine", parts);
            }
            if (mask == "xyzw".Substring(0, source.type.width)) return source;
            return new Value(new Shape(mask.Length, source.type.precision), "swizzle", new[] { source }, mask);
        }

        static Value ConvertTo(HLSLSyntaxNode at, Value value, Shape type)
        {
            if (type.kind == Kind.Boolean) return Predicate(at, value);
            if (type.kind == Kind.Matrix && type.kind == value.type.kind && type.width == value.type.width)
            {
                if (type.precision == value.type.precision) return value;
                return new Value(type, "matrix", Enumerable.Range(0, type.width).Select(i => Row(value, i)).ToArray());
            }
            if (value.type.kind == Kind.Boolean && type.kind == Kind.Number)
                value = new Value(new Shape(1, type.precision), "branch", new[] { value,
                    new Value(new Shape(1, type.precision), "literal", number: 1), new Value(new Shape(1, type.precision), "literal") });
            if (value.type.kind != Kind.Number || type.kind != Kind.Number)
                throw Error(at, "Incompatible resource or matrix assignment.");
            if (value.type.width != type.width)
            {
                if (value.type.width < type.width && value.type.width != 1)
                    throw Error(at, "Vector widening needs an explicit constructor.");
                value = Swizzle(at, value, value.type.width == 1 ? new string('x', type.width) : "xyzw".Substring(0, type.width));
            }
            if (value.op == "literal") return new Value(type, "literal", number: value.number);
            if (value.integer && value.type.precision == type.precision)
                return new Value(type, value.op, value.args);
            return value.type.precision == type.precision ? value : new Value(type, "cast", new[] { value });
        }

        static Value Construct(HLSLSyntaxNode at, Shape type, Value[] args)
        {
            if (type.kind == Kind.Matrix) return ConstructMatrix(at, type, args);
            if (args.Length == 1) return ConvertTo(at, args[0], type);
            if (args.Any(a => a.type.kind != Kind.Number)) throw Error(at, "Expected numeric vector components.");
            if (args.Sum(a => a.type.width) != type.width) throw Error(at, "Incorrect vector constructor width.");
            var components = new List<Value>();
            foreach (var arg in args)
                for (int i = 0; i < arg.type.width; i++)
                    components.Add(arg.type.width == 1 ? arg : Swizzle(at, arg, "xyzw"[i].ToString()));
            return new Value(type, "vector", components.ToArray());
        }

        Value Binary(HLSLSyntaxNode at, OperatorKind op, Value left, Value right)
        {
            if (op is OperatorKind.LogicalAnd or OperatorKind.LogicalOr)
                return new Value(new Shape(1, precision, Kind.Boolean), op == OperatorKind.LogicalAnd ? "&&" : "||",
                    new[] { Predicate(at, left), Predicate(at, right) });
            if (op is OperatorKind.Equals or OperatorKind.NotEquals or OperatorKind.LessThan or OperatorKind.LessThanOrEquals
                or OperatorKind.GreaterThan or OperatorKind.GreaterThanOrEquals)
                return Compare(at, op, left, right);
            if (left.type.kind != Kind.Number || right.type.kind != Kind.Number)
                throw Error(at, "Use mul for matrix multiplication. Other arithmetic needs numeric vectors or scalars.");
            if (branchDepth > 0 && op is (OperatorKind.Div or OperatorKind.DivAssignment) && (right.op != "literal" || right.number == 0))
                throw Error(at, "Branch evaluates both paths. Cannot move a guarded division outside its condition.");
            if (left.integer && right.integer)
                throw Error(at, "Integer-only arithmetic requires an explicit float conversion.");
            string name = op switch
            {
                OperatorKind.Plus or OperatorKind.PlusAssignment => "+",
                OperatorKind.Minus or OperatorKind.MinusAssignment => "-",
                OperatorKind.Mul or OperatorKind.MulAssignment => "*",
                OperatorKind.Div or OperatorKind.DivAssignment => "/",
                _ => throw Error(at, $"Unsupported operator '{op}'.")
            };
            if (name == "-" && left.op == "literal" && left.number == 1)
                return new Value(right.type, "oneMinus", new[] { right });
            return Operation(at, name, new[] { left, right });
        }

        Value Call(HLSLSyntaxNode at, string name, Value[] args)
        {
            if (name is "mul" or "determinant" or "transpose") return MatrixCall(at, name, args);
            if (args.Any(a => a.type.kind != Kind.Number)) throw Error(at, $"Expected numeric arguments for '{name}'.");
            if (name is "WhimBlitLinearLOD" or "WhimBlitPointLOD" && args.Length == 2 &&
                args[1].op == "literal" && args[1].number == 0)
                return Call(at, name.Substring(0, name.Length - 3), new[] { args[0] });
            if (name is "WhimBlitLinear" or "WhimBlitPoint")
            {
                if (args.Length != 1 || args[0].type.width != 2) throw Error(at, "Blit Source needs float2 UV.");
                return new Value(new Shape(4, Precision.Single), "blit", args, mask: name);
            }
            if (branchDepth > 0 && name is ("ddx" or "ddy" or "fwidth" or "sqrt" or "rsqrt" or "log" or "log2" or "log10" or
                "rcp" or "normalize" or "pow" or "fmod" or "asin" or "acos" or "atan2" or "smoothstep"))
                throw Error(at, $"Branch would evaluate '{name}' on both paths.");
            int arity = name switch
            {
                "abs" or "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "sinh" or "cosh" or "tanh" or
                "ceil" or "floor" or "round" or "trunc" or "frac" or "sign" or "saturate" or "sqrt" or "rsqrt" or
                "log" or "log2" or "log10" or "exp" or "exp2" or "length" or "normalize" or "rcp" or
                "ddx" or "ddy" or "fwidth" or "degrees" or "radians" => 1,
                "min" or "max" or "dot" or "distance" or "cross" or "pow" or "step" or "atan2" or "fmod" or "reflect" => 2,
                "smoothstep" or "lerp" or "clamp" => 3,
                _ => throw Error(at, $"Cannot expand function '{name}'.")
            };
            if (args.Length != arity) throw Error(at, $"Expected {arity} arguments for '{name}'.");
            if (name == "cross" && args.Any(a => a.type.width != 3)) throw Error(at, "cross requires two float3 vectors.");
            return Operation(at, name, args);
        }

        static Value Operation(HLSLSyntaxNode at, string name, Value[] args)
        {
            int width = args.Max(a => a.type.width);
            if (args.Any(a => a.type.width != 1 && a.type.width != width))
                throw Error(at, "Different vector widths require an explicit swizzle.");
            var p = CommonPrecision(args);
            if (name is "dot" or "length" or "distance") width = 1;
            return new Value(new Shape(width, p), name, args);
        }
    }
}
