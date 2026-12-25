// This post-graph include sees the pass's actual vert, PackedVaryings and
// vertex graph. No fragment interface is copied or re-packed by WhimShader.
struct WhimGeometryInput
{
    float4 clipPosition : SV_POSITION;
    float3 pos : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float4 tangent : TEXCOORD2;
    float4 color : TEXCOORD3;
    float4 uv : TEXCOORD4;
#if defined(ATTRIBUTES_NEED_TEXCOORD1)
    float4 uv1 : TEXCOORD5;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD2)
    float4 uv2 : TEXCOORD6;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD3)
    float4 uv3 : TEXCOORD7;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD4)
    float4 uv4 : TEXCOORD8;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD5)
    float4 uv5 : TEXCOORD9;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD6)
    float4 uv6 : TEXCOORD10;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD7)
    float4 uv7 : TEXCOORD11;
#endif
#if defined(ATTRIBUTES_NEED_VERTEXID)
    nointerpolation uint vertexID : TEXCOORD12;
#endif
#if UNITY_ANY_INSTANCING_ENABLED
    nointerpolation uint instanceID : TEXCOORD13;
#endif
};

WhimGeometryInput WhimGeometryVertex(Attributes v)
{
    UNITY_SETUP_INSTANCE_ID(v);
    WhimGeometryInput o = (WhimGeometryInput)0;
    o.clipPosition = TransformObjectToHClip(v.positionOS);
    o.pos = v.positionOS;
    o.normal = v.normalOS;
    o.tangent = v.tangentOS;
    o.color = v.color;
    o.uv = v.uv0;
#if defined(ATTRIBUTES_NEED_TEXCOORD1)
    o.uv1 = v.uv1;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD2)
    o.uv2 = v.uv2;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD3)
    o.uv3 = v.uv3;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD4)
    o.uv4 = v.uv4;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD5)
    o.uv5 = v.uv5;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD6)
    o.uv6 = v.uv6;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD7)
    o.uv7 = v.uv7;
#endif
#if defined(ATTRIBUTES_NEED_VERTEXID)
    o.vertexID = v.vertexID;
#endif
    UNITY_TRANSFER_INSTANCE_ID(v, o);
    return o;
}

Attributes WhimGeometryAttributes(WhimGeometryInput src)
{
    Attributes a = (Attributes)0;
    a.positionOS = src.pos;
    a.normalOS = src.normal;
    a.tangentOS = src.tangent;
    a.color = src.color;
    a.uv0 = src.uv;
#if defined(ATTRIBUTES_NEED_TEXCOORD1)
    a.uv1 = src.uv1;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD2)
    a.uv2 = src.uv2;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD3)
    a.uv3 = src.uv3;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD4)
    a.uv4 = src.uv4;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD5)
    a.uv5 = src.uv5;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD6)
    a.uv6 = src.uv6;
#endif
#if defined(ATTRIBUTES_NEED_TEXCOORD7)
    a.uv7 = src.uv7;
#endif
#if defined(ATTRIBUTES_NEED_VERTEXID)
    a.vertexID = src.vertexID;
#endif
    UNITY_TRANSFER_INSTANCE_ID(src, a);
    return a;
}

#if defined(SG_MOTION_VECTORS_PASS_INCLUDED)
struct WhimGeometryOutput
{
    PackedVaryings surface;
    PackedMotionVectorPassVaryings motion;
};
#else
#define WhimGeometryOutput PackedVaryings
#endif

[maxvertexcount(WHIM_MAX_VERTICES)]
void WhimGeometryMain(WHIM_INPUT WhimGeometryInput src[WHIM_COUNT],
    uint primitiveID : SV_PrimitiveID, inout WHIM_STREAM<WhimGeometryOutput> outputStream)
{
    Attributes basis = WhimGeometryAttributes(src[0]);
    UNITY_SETUP_INSTANCE_ID(basis);
    whimPrimitiveID = primitiveID;
    whimCenterWeights = float3(1, WHIM_COUNT > 1, WHIM_COUNT > 2) / (float)WHIM_COUNT;
    [unroll] for (int i = 0; i < 3; ++i)
    {
        int index = min(i, WHIM_COUNT - 1);
        whimSource[i].pos = src[index].pos;
        whimSource[i].normal = src[index].normal;
        whimSource[i].color = src[index].color;
        whimSource[i].uv = src[index].uv.xy;
        whimSource[i].restart = 0;
    }

#if WHIM_COPIES > 1
    [loop] for (uint copyIndex = 0; copyIndex < WHIM_COPIES; ++copyIndex)
#else
    const uint copyIndex = 0;
#endif
    {
        // Evaluate each primitive program once per copy. The subsequent normal
        // vertex calls only evaluate the position, vertex blocks and interpolators.
        whimIteration = copyIndex;
        whimCount = 0;
        whimBuilding = true;
        BuildVertexDescription(basis);
        whimBuilding = false;
        [loop] for (uint k = 0; k < whimCount; ++k)
        {
            WhimGeoVertex v = whimVertices[k];
            Attributes a = basis;
            a.positionOS = v.pos;
            a.normalOS = v.normal;
            a.uv0.xy = v.uv;
            a.color = v.color;
            float3 t = basis.tangentOS.xyz - v.normal * dot(basis.tangentOS.xyz, v.normal);
            if (dot(t,t) < 1e-8) t = cross(abs(v.normal.y) < .99 ? float3(0,1,0) : float3(1,0,0), v.normal);
            a.tangentOS = float4(WhimGeoUnit(t), basis.tangentOS.w < 0 ? -1 : 1);
            WhimGeometryOutput result;
#if defined(SG_MOTION_VECTORS_PASS_INCLUDED)
            MotionVectorPassAttributes previous = (MotionVectorPassAttributes)0;
            previous.previousPositionOS = a.positionOS;
            vert(a, previous, result.motion, result.surface);
#else
            result = vert(a);
#endif
            outputStream.Append(result);
            if (v.restart != 0) outputStream.RestartStrip();
        }
        outputStream.RestartStrip();
    }
}
