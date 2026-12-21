using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.ShaderGraph.Internal;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimHlslBody
    {
        int branchDepth;

        static Precision CommonPrecision(params Value[] args) =>
            args.Any(a => a.type.precision == Precision.Single) ? Precision.Single :
            args.Any(a => a.type.precision == Precision.Graph) ? Precision.Graph : Precision.Half;

        static Value Predicate(HLSLSyntaxNode at, Value value)
        {
            if (value.type.kind == Kind.Boolean) return value;
            if (!value.type.Scalar) throw Error(at, "Expected a scalar condition.");
            return Compare(at, OperatorKind.NotEquals, value, new Value(value.type, "literal"));
        }

        static Value Compare(HLSLSyntaxNode at, OperatorKind op, Value a, Value b)
        {
            if (!a.type.Scalar || !b.type.Scalar)
            {
                if (a.type.kind != Kind.Boolean || b.type.kind != Kind.Boolean ||
                    op is not (OperatorKind.Equals or OperatorKind.NotEquals))
                    throw Error(at, "Comparison needs two scalars or two booleans.");
                var number = new Shape(1, CommonPrecision(a, b));
                a = ConvertTo(at, a, number);
                b = ConvertTo(at, b, number);
            }
            return new Value(new Shape(1, CommonPrecision(a, b), Kind.Boolean), "compare", new[] { a, b }, op.ToString());
        }

        static Value Select(HLSLSyntaxNode at, Value predicate, Value yes, Value no)
        {
            if (ReferenceEquals(yes, no)) return yes;
            if (yes.type.kind == Kind.Boolean && no.type.kind == Kind.Boolean)
            {
                var number = new Shape(1, CommonPrecision(yes, no));
                return Predicate(at, Select(at, predicate, ConvertTo(at, yes, number), ConvertTo(at, no, number)));
            }
            if (yes.type.kind != Kind.Number || no.type.kind != Kind.Number ||
                yes.type.width != no.type.width && !yes.type.Scalar && !no.type.Scalar)
                throw Error(at, "Branch requires compatible numeric values.");
            var type = new Shape(Math.Max(yes.type.width, no.type.width), CommonPrecision(yes, no));
            return new Value(type, "branch", new[] { predicate, yes, no }, integer: yes.integer && no.integer);
        }

        // Branch computes both inputs. Only expressions safe to hoist may be built
        // here. A value already computed before the branch can always be reused.
        Value ConditionalExpression(ExpressionNode expression)
        {
            branchDepth++;
            try { return Expression(expression); }
            finally { branchDepth--; }
        }

        void Scope(StatementNode statement)
        {
            var outer = new HashSet<string>(types.Keys);
            if (statement is BlockNode block)
                foreach (var item in block.Statements) Statement(item);
            else Statement(statement);
            foreach (var name in types.Keys.Where(name => !outer.Contains(name)).ToArray())
            {
                bindings.Remove(name);
                types.Remove(name);
                constants.Remove(name);
            }
        }

        void Conditional(IfStatementNode statement)
        {
            var predicate = Predicate(statement, Expression(statement.Condition));
            var before = new Dictionary<string, Value>(bindings);
            Dictionary<string, Value> Path(StatementNode body)
            {
                if (body == null) return before;
                branchDepth++;
                try
                {
                    Scope(body);
                    return new Dictionary<string, Value>(bindings);
                }
                finally
                {
                    branchDepth--;
                    bindings.Clear();
                    foreach (var pair in before) bindings.Add(pair.Key, pair.Value);
                }
            }

            var yes = Path(statement.Body);
            var no = Path(statement.ElseClause);
            foreach (var name in types.Keys)
            {
                yes.TryGetValue(name, out var a);
                no.TryGetValue(name, out var b);
                if (a == b) { if (a != null) bindings[name] = a; continue; }
                if (a == null || b == null || Incomplete(a) || Incomplete(b))
                    throw Error(statement, $"'{name}' must have a complete value on both paths.");
                bindings[name] = Select(statement, predicate, a, b);
            }
        }

        static string Channels(HLSLSyntaxNode at, Shape type, string mask)
        {
            if (type.kind != Kind.Number || string.IsNullOrEmpty(mask) || mask.Length > 4)
                throw Error(at, "Expected vector components.");
            string alphabet = "xyzw".Contains(mask[0]) ? "xyzw" : "rgba";
            if (mask.Any(c => alphabet.IndexOf(c) < 0 || alphabet.IndexOf(c) >= type.width))
                throw Error(at, $"Invalid swizzle '.{mask}'.");
            return new string(mask.Select(c => "xyzw"[alphabet.IndexOf(c)]).ToArray());
        }

        static bool Incomplete(Value value) => value.op == "combine" && value.args.Any(v => v == null);

        void WriteComponents(AssignmentExpressionNode assignment, IdentifierExpressionNode id, string mask)
        {
            string name = id.GetName();
            if (!types.TryGetValue(name, out var type) || constants.Contains(name))
                throw Error(id, $"Cannot write to '{name}'.");
            mask = Channels(id, type, mask);
            if (mask.Distinct().Count() != mask.Length)
                throw Error(id, "A component cannot be written twice in one assignment.");

            // Capture all right-hand channels first, including for v.xy = v.yx.
            bindings.TryGetValue(name, out var previous);
            var value = Expression(assignment.Right);
            if (assignment.Operator != OperatorKind.Assignment)
            {
                if (previous == null) throw Error(id, $"'{name}' has no previous value.");
                value = Binary(assignment, assignment.Operator, Swizzle(id, previous, mask), value);
            }
            value = ConvertTo(assignment, value, new Shape(mask.Length, type.precision));
            if (mask == "xyzw".Substring(0, type.width)) { bindings[name] = value; return; }
            var channels = new Value[type.width];
            for (int i = 0; i < channels.Length; i++)
            {
                int index = mask.IndexOf("xyzw"[i]);
                if (index >= 0) channels[i] = Swizzle(id, value, "xyzw"[index].ToString());
                else if (previous?.op == "combine") channels[i] = previous.args[i];
                else if (previous != null) channels[i] = Swizzle(id, previous, "xyzw"[i].ToString());
            }
            bindings[name] = new Value(type, "combine", channels);
        }
    }
}
