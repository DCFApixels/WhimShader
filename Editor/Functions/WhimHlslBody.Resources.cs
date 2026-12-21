using System;
using System.Linq;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimHlslBody
    {
        static Value ConstructMatrix(HLSLSyntaxNode at, Shape type, Value[] args)
        {
            if (args.Length == 1 && args[0].type.kind == Kind.Matrix) return ConvertTo(at, args[0], type);
            int n = type.width;
            if (args.Any(a => a.type.kind != Kind.Number) || args.Sum(a => a.type.width) != n * n)
                throw Error(at, $"Expected {n * n} components in row order.");
            var rowType = new Shape(n, type.precision);
            if (args.All(a => a.type.width == n))
                return new Value(type, "matrix", args.Select(a => ConvertTo(at, a, rowType)).ToArray());
            var scalar = new Shape(1, type.precision);
            var cells = args.SelectMany(a => Enumerable.Range(0, a.type.width)
                .Select(i => ConvertTo(at, Swizzle(at, a, "xyzw"[i].ToString()), scalar))).ToArray();
            var rows = Enumerable.Range(0, n).Select(i => new Value(rowType, "vector", cells.Skip(i * n).Take(n).ToArray())).ToArray();
            return new Value(type, "matrix", rows);
        }

        Value MatrixRow(ElementAccessExpressionNode at)
        {
            var matrix = Expression(at.Target);
            if (matrix.type.kind != Kind.Matrix || at.Index is not LiteralExpressionNode index ||
                !int.TryParse(index.Lexeme, out int row) || row < 0 || row >= matrix.type.width)
                throw Error(at, "Expected a valid constant matrix row index.");
            return Row(matrix, row);
        }

        static Value Row(Value matrix, int row) => matrix.op == "matrix" ? matrix.args[row] :
            new Value(new Shape(matrix.type.width, matrix.type.precision), "row", new[] { matrix }, number: row);

        static Value MatrixCall(HLSLSyntaxNode at, string name, Value[] args)
        {
            if (name != "mul")
            {
                if (args.Length != 1 || args[0].type.kind != Kind.Matrix)
                    throw Error(at, $"{name} requires a square matrix.");
                var type = args[0].type;
                return new Value(name == "transpose" ? type : new Shape(1, type.precision), name, args);
            }
            if (args.Length != 2 || args.Any(v => v.type.kind is not (Kind.Matrix or Kind.Number)))
                throw Error(at, "mul requires two numeric arguments.");
            var a = args[0].type;
            var b = args[1].type;
            if (a.kind == Kind.Number && b.kind == Kind.Number)
            {
                if (a.Scalar || b.Scalar) return Operation(at, "*", args);
                return Operation(at, "dot", args);
            }
            if (a.width != b.width) throw Error(at, "Matrix multiplication requires matching dimensions.");
            var kind = a.kind == b.kind ? Kind.Matrix : Kind.Number;
            return new Value(new Shape(a.width, CommonPrecision(args), kind), "mul", args);
        }

        Value Sample(FunctionCallExpressionNode call)
        {
            bool lod = call.Name.GetName() == "SAMPLE_TEXTURE2D_LOD";
            if (branchDepth > 0) throw Error(call, "Cannot sample a texture conditionally with Branch.");
            var args = call.Arguments;
            if (args.Count != (lod ? 4 : 3)) throw Error(call, "Incorrect texture sampling arguments.");

            Value Resource(ExpressionNode expr, string member)
            {
                if (expr is IdentifierExpressionNode id && Read(id) is Value bare && bare.type.bare) return bare;
                if (expr is FieldAccessExpressionNode access && access.Name.Identifier == member &&
                    access.Target is IdentifierExpressionNode wrapper && Read(wrapper) is Value value && !value.type.bare)
                    return value;
                throw Error(expr, $"Use .{member} for Unity resources or supply a Bare port.");
            }
            var tex = Resource(args[0], "tex");
            var sampler = Resource(args[1], "samplerstate");
            if (tex.type.kind != Kind.Texture || sampler != tex && sampler.type.kind != Kind.Sampler)
                throw Error(call, "Use a Texture2D and its own sampler or a separate SamplerState port.");
            bool transform = false;
            var coords = args[2];
            if (coords is MethodCallExpressionNode method && method.Name.Identifier == "GetTransformedUV" &&
                method.Arguments.Count == 1 && method.Target is IdentifierExpressionNode obj && Read(obj) == tex && !tex.type.bare)
            {
                transform = true;
                coords = method.Arguments[0];
            }
            var uv = Expression(coords);
            if (uv.type.kind != Kind.Number || uv.type.width != 2) throw Error(coords, "Texture UV must be a float2.");
            Value[] values = lod ? new[] { tex, sampler, uv, Expression(args[3]) } : new[] { tex, sampler, uv };
            if (lod && !values[3].type.Scalar) throw Error(args[3], "LOD must be scalar.");
            return new Value(new Shape(4, precision), "sample", values, transform ? "transform" : null);
        }
    }
}
