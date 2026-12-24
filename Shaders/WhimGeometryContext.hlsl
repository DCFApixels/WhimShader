#ifndef WHIM_GEOMETRY
#define WHIM_GEOMETRY

// Per-invocation scratch. Only a pass containing Geometry Stage includes this file.
// All positions and directions use object space. UV is the generated UV0.xy.
struct WhimGeoVertex
{
    float3 pos;
    float3 normal;
    float2 uv;
    float4 color;
    uint restart;
};

static WhimGeoVertex whimSource[3];
static WhimGeoVertex whimVertices[24]; // WhimGeometryProgram.MaxVertices
static float3 whimCenterWeights;
static uint whimCount, whimPrimitiveID, whimIteration;
static bool whimBuilding;

float3 WhimGeoUnit(float3 v)
{
    return v * rsqrt(max(dot(v, v), 1e-20));
}

float3 WhimGeoCross()
{
    return cross(whimSource[1].pos - whimSource[0].pos, whimSource[2].pos - whimSource[0].pos);
}

WhimGeoVertex WhimGeoSample(float3 weights)
{
    float sum = dot(weights, float3(1, 1, 1));
    float3 w = abs(sum) > 1e-7 ? weights / sum : whimCenterWeights;
    WhimGeoVertex v = (WhimGeoVertex)0;
    [unroll] for (int i = 0; i < 3; i++)
    {
        v.pos += w[i] * whimSource[i].pos;
        v.normal += w[i] * whimSource[i].normal;
        v.uv += w[i] * whimSource[i].uv;
        v.color += w[i] * whimSource[i].color;
    }
    v.normal = WhimGeoUnit(v.normal);
    return v;
}

void WhimGeoRestart()
{
    if (whimCount > 0) whimVertices[whimCount - 1].restart = 1;
}

void WhimGeoPush(float3 pos, float3 normal, float2 uv, float4 color)
{
    WhimGeoVertex v;
    v.pos = pos;
    v.normal = WhimGeoUnit(normal);
    v.uv = uv;
    v.color = color;
    v.restart = 0;
    whimVertices[whimCount++] = v;
}

void WhimGeoTriangle(float3 a, float3 b, float3 c)
{
    float3 n = cross(b - a, c - a);
    WhimGeoPush(a, n, float2(0,0), 1);
    WhimGeoPush(b, n, float2(1,0), 1);
    WhimGeoPush(c, n, float2(0,1), 1);
    WhimGeoRestart();
}

void WhimGeoQuad(float3 a, float3 b, float3 c, float3 d)
{
    float3 n = cross(b - a, c - a);
    WhimGeoPush(a, n, float2(0,0), 1);
    WhimGeoPush(b, n, float2(1,0), 1);
    WhimGeoPush(c, n, float2(0,1), 1);
    WhimGeoPush(d, n, float2(1,1), 1);
    WhimGeoRestart();
}

void WhimGeoLine(float3 a, float3 b)
{
    WhimGeoPush(a, whimSource[0].normal, float2(0,0), 1);
    WhimGeoPush(b, whimSource[0].normal, float2(1,0), 1);
}

void WhimGeoBillboard(float3 center, float2 size)
{
    float3 x = TransformWorldToObjectDir(UNITY_MATRIX_I_V._m00_m10_m20) * size.x * .5;
    float3 y = TransformWorldToObjectDir(UNITY_MATRIX_I_V._m01_m11_m21) * size.y * .5;
    float3 n = cross(y, x);
    WhimGeoPush(center - x - y, n, float2(0,0), 1);
    WhimGeoPush(center - x + y, n, float2(0,1), 1);
    WhimGeoPush(center + x - y, n, float2(1,0), 1);
    WhimGeoPush(center + x + y, n, float2(1,1), 1);
}

void WhimGeoRibbon(float3 root, float3 direction, float3 side, float width, float tipWidth, float3 bend)
{
    side = WhimGeoUnit(side);
    [unroll] for (int i = 0; i < 4; i++)
    {
        float t = i / 3.0;
        float3 center = root + t * direction + t * t * bend;
        float3 across = .5 * lerp(width, tipWidth, t) * side;
        float3 n = cross(side, direction + 2 * t * bend);
        WhimGeoPush(center - across, n, float2(0,t), 1);
        WhimGeoPush(center + across, n, float2(1,t), 1);
    }
}

void WhimGeoBox(float3 center, float3 size)
{
    float3 x = float3(size.x, 0, 0), y = float3(0, size.y, 0), z = float3(0, 0, size.z);
    float3 p = center - .5 * size;
    WhimGeoQuad(p, p+y, p+x, p+y+x);
    WhimGeoQuad(p+z, p+x+z, p+y+z, p+x+y+z);
    WhimGeoQuad(p, p+z, p+y, p+y+z);
    WhimGeoQuad(p+x, p+x+y, p+x+z, p+x+y+z);
    WhimGeoQuad(p, p+x, p+z, p+x+z);
    WhimGeoQuad(p+y, p+y+z, p+x+y, p+x+y+z);
}

float3 WhimGeoRotate(float3 v, float3 s, float3 c)
{
    v.yz = v.yz * c.x + float2(-v.z, v.y) * s.x;
    v.zx = v.zx * c.y + float2(-v.x, v.z) * s.y;
    v.xy = v.xy * c.z + float2(-v.y, v.x) * s.z;
    return v;
}

void WhimGeoTransform(uint first, float3 offset, float3 rotation, float3 scale)
{
    float3 s, c;
    sincos(radians(rotation), s, c);
    float3 normalScale = scale.yzx * scale.zxy;
    for (uint i = first; i < whimCount; ++i)
    {
        whimVertices[i].pos = offset + WhimGeoRotate(whimVertices[i].pos * scale, s, c);
        whimVertices[i].normal = WhimGeoUnit(WhimGeoRotate(whimVertices[i].normal * normalScale, s, c));
    }
}

void WhimGeoSourceTriangle()
{
    WhimGeoRestart();
    [unroll] for (int i = 0; i < 3; ++i) whimVertices[whimCount++] = whimSource[i];
}

WhimGeoVertex WhimGeoMid(WhimGeoVertex a, WhimGeoVertex b)
{
    WhimGeoVertex m;
    m.pos = (a.pos + b.pos) * .5;
    m.normal = WhimGeoUnit(a.normal + b.normal);
    m.uv = (a.uv + b.uv) * .5;
    m.color = (a.color + b.color) * .5;
    m.restart = 0;
    return m;
}

void WhimGeoFace(WhimGeoVertex a, WhimGeoVertex b, WhimGeoVertex c)
{
    a.restart = b.restart = 0;
    c.restart = 1;
    whimVertices[whimCount++] = a;
    whimVertices[whimCount++] = b;
    whimVertices[whimCount++] = c;
}

void WhimGeoSubdivide(uint first)
{
    WhimGeoVertex a = whimVertices[first], b = whimVertices[first+1], c = whimVertices[first+2];
    WhimGeoVertex ab = WhimGeoMid(a,b), bc = WhimGeoMid(b,c), ca = WhimGeoMid(c,a);
    whimCount = first;
    WhimGeoRestart();
    WhimGeoFace(a,ab,ca);
    WhimGeoFace(ab,b,bc);
    WhimGeoFace(ca,bc,c);
    WhimGeoFace(ab,bc,ca);
}

void WhimGeoExtrude(uint first, float3 d)
{
    float3 a = whimVertices[first].pos, b = whimVertices[first+1].pos, c = whimVertices[first+2].pos;
    if (dot(cross(b-a, c-a), d) < 0) { float3 swap = b; b = c; c = swap; }
    whimCount = first;
    WhimGeoRestart();
    WhimGeoTriangle(a,c,b);
    WhimGeoTriangle(a+d,b+d,c+d);
    WhimGeoQuad(a,b,a+d,b+d);
    WhimGeoQuad(b,c,b+d,c+d);
    WhimGeoQuad(c,a,c+d,a+d);
}
#endif
