// Offline artwork for WhimShader. Run with Node and sharp installed outside Unity.
// Keep the WhimTex atlas independent so it can be updated byte-for-byte.
'use strict';
const sharp = require('sharp');
const fs = require('node:fs');
const path = require('node:path');
const folder = path.resolve(__dirname, '../Editor/UI/Thumbnails');
const size = 64, pad = 2, cell = size + 2 * pad, columns = 8;
const bg = '#21252b', muted = '#3f5267', line = '#6b859d', ice = '#e1ebf6';
const cyan = '#5cdbeb', gold = '#ffba67', green = '#74e28b', red = '#ff686f', blue = '#74a7ff';
const art = new Map();
function tile(kind, elements, background = bg) {
    if (art.has(kind)) throw Error('Duplicate ' + kind);
    const svg = '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 32 32">' +
        rect(0, 0, 32, 32, background) + elements + '</svg>';
    art.set(kind, sharp(Buffer.from(svg)));
}
const rect = (x,y,w,h,fill,r=0) => '<rect x="'+x+'" y="'+y+'" width="'+w+'" height="'+h+'" rx="'+r+'" fill="'+fill+'"/>';
const dot = (x,y,r,fill) => '<circle cx="'+x+'" cy="'+y+'" r="'+r+'" fill="'+fill+'"/>';
const shape = (d,fill,ink='none',width=1) => '<path d="'+d+'" fill="'+fill+'" stroke="'+ink+'" stroke-width="'+width+'" stroke-linecap="round" stroke-linejoin="round"/>';
const stroke = (d,ink,width=1.5) => shape(d,'none',ink,width);
const repeat = (count,draw) => Array.from({length:count},(_,i)=>draw(i)).join('');
const ramp = (id,colors,vertical=false) => '<linearGradient id="'+id+'" '+(vertical?'x2="0" y2="1"':'')+'>'+colors.map((c,i)=>'<stop offset="'+i/(colors.length-1)+'" stop-color="'+c+'"/>').join('')+'</linearGradient>';
const ref = id => 'url(#'+id+')';
const clip = (id,mask,content) => '<clipPath id="'+id+'">'+mask+'</clipPath><g clip-path="'+ref(id)+'">'+content+'</g>';
const arrow = (x,y,dx,dy,ink) => '<g transform="translate('+x+' '+y+') rotate('+Math.atan2(dy,dx)*180/Math.PI+')">'+
    stroke('M0 0H'+Math.hypot(dx,dy)+'m-3 -3l3 3-3 3',ink,1.8)+'</g>';

// Logic, face orientation and channel selection.
tile('Boolean',rect(2.5,8.5,27,15,'#24747f',7.5)+dot(22,16,5.4,cyan)+stroke('M7 16l2.2 2.3 4-5',ice,1.65));
const left = dot(11.52,14.08,8.64,'white');
tile('Nand',clip('intersection', left, dot(20.48,14.08,8.64,'#212121'))+
    '<g fill="none">'+[[11.52,'#ffc593'],[20.48,'#dbbfff']].map(([x,c])=>
    '<circle cx="'+x+'" cy="14.08" r="8.64" fill="none" stroke="'+c+'" stroke-width="1.25"/>').join('')+'</g>','#4ec8d9');
tile('IsFrontFace',shape('M3 26L9 5 28 23Z','#326471',cyan,1.45)+dot(13,18,2,ice)+arrow(13,18,11,-13,gold));
tile('ChannelMask',repeat(4,i=>{
    const y=4+6.6*i, ink=[red,green,blue,'#cd99ff'][i];
    return rect(2,y,7,4.2,ink)+stroke('M10 '+(y+2.1)+'h12',muted,1)+
        rect(23,y,7,4.2,i===1?muted:ink)+(i===1?stroke('M14 11l4 4m0-4-4 4',gold,1.65):stroke('M14 '+(y+2)+'h4',ink,2));
}));

// Scene inputs.
tile('Camera',shape('M18 13L29 6V26L18 19Z','#62452d',gold,1.5)+rect(2,9,15,14,cyan,2)+
    rect(4,11,11,10,muted,1)+rect(6,6,6,2,cyan,0.7)+dot(9.5,16,3,ice));
const faces=['M3 9L16 2 29 9 16 16Z','M3 9L16 16V30L3 23Z','M16 16L29 9V23L16 30Z'];
tile('Object',faces.map((d,i)=>shape(d,[ice,cyan,'#337f97'][i],bg,1.2)).join(''));
tile('Screen',rect(2,5,28,19,cyan,2)+rect(4,7,24,15,bg,0.7)+stroke('M12 28h8M16 24v4',line,2)+
    stroke('M7 12v-2h3M22 19h3v-2',ice,1.2)+arrow(11,17,9,-5,gold));
const ridge=['M0 16L9 7 15 13 21 9 32 17V32H0Z','M0 22L5 15 12 21 24 10 32 19V32H0Z','M0 30L12 18 18 24 22 21 32 29V32H0Z'];
function mountains(colors) {
    return rect(0,0,32,32,colors[0])+dot(24.5,5.5,3,colors[1])+ridge.map((d,i)=>shape(d,colors[i+2])).join('');
}
const fog=ramp('mist',['#536b85','#c4e3ee'],true)+mountains([ref('mist'),'#ffdda3','#92b0bd','#577b88','#254356']);
tile('Fog',fog+stroke('M1 19H18M7 23h24M0 27h16',ice,1.6));

// Orthographic unit cube resting on y = -0.5. All three views use the same
// intersections and framing. Tone the floor separately to retain the silhouette.
function depthTiles() {
    const {sin, cos, min, max, abs, exp, hypot, PI} = Math;
    const az = 44 * PI / 180, el = 29.5 * PI / 180;
    const cx = sin(az)*cos(el), cy = sin(el), cz = cos(az)*cos(el);
    const scale = 24.5 / (sin(az) + cos(az));
    const res = 256, raw = {width:res, height:res, channels:3};
    const depth = Buffer.alloc(res*res*3), fetch = Buffer.alloc(depth.length), diff = Buffer.alloc(depth.length);
    const clamp = x => min(1, max(0, x));
    const mix = (a,b,t) => a + (b-a)*clamp(t);
    const outline = [23,31,42], focus = [92,220,236], pixel = [255,188,105];
    const glow = [135,226,241], highlight = [240,255,255];
    for (let j=0; j<res; j++) for (let i=0; i<res; i++) {
        const px = (i+.5)/8, py = (j+.5)/8;
        const u = (px-16)/scale, v = (15.1-py)/scale;
        const x = u*cos(az)-v*sin(az)*sin(el), y = v*cos(el), z = -u*sin(az)-v*cos(az)*sin(el);
        const tx = (.5-x)/cx, ty = (.5-y)/cy, tz = (.5-z)/cz;
        const floor = (-.5-y)/cy, front = min(tx,ty,tz);
        const cube = front >= max((-.5-x)/cx, floor, (-.5-z)/cz);
        const distance = hypot(max(0,abs(x+cx*floor)-.5), max(0,abs(z+cz*floor)-.5));
        const contact = exp(-12*distance), plane = clamp((floor+1.55)/2.75);
        const face = front === ty ? 33 : front === tz ? -9 : 5;
        const gray = cube ? 68 + 152*clamp((front+.45)/1.32) + face : 17 + 139*plane - 22*contact;

        // Fetch marks a single sample. Difference highlights the zero-gap region.
        const dx = abs(px-21), dy = abs(py-18), r = max(dx,dy), w = min(dx,dy);
        const border = (r<4.8 && r>=2.6 && w>=1.3) || r<1.85;
        const corner = r<4.26 && r>=3.1 && w>=1.9;
        const edge = cube ? exp(-7*(front-floor)) : contact;
        const base = cube ? gray*.68 : 17+61*plane;
        for (let c=0; c<3; c++) {
            const index = (j*res+i)*3+c;
            depth[index] = Math.round(gray);
            fetch[index] = Math.round(r<1.05 ? pixel[c] : corner ? focus[c] :
                border ? mix(gray,outline[c],.96) : gray);
            diff[index] = Math.round(mix(mix(base,glow[c],edge*1.55),highlight[c],edge**2.2));
        }
    }
    art.set('SceneDepth', sharp(depth,{raw}));
    art.set('FetchSceneDepth', sharp(fetch,{raw}));
    art.set('SceneDepthDifference', sharp(diff,{raw}));
}
depthTiles();

tile('TerrainProperties',ramp('terrain',['#8cbd82','#285f63'],true)+rect(0,0,32,32,ref('terrain'))+
    repeat(7,i=>'<g transform="translate(13 14) scale('+(0.25+i*0.29)+')">'+
        stroke('M-12 1C-9-4-11-10-3-10C4-10 2-5 10-5C18-5 15 3 11 5C4 8 0 15-7 11Q-15 6-12 1Z',
            i%3===0?'#fae3a7':'#173d46',1.2/(0.25+i*0.29))+'</g>'));

// Match the white silhouette on black used for Polygon in WhimTex.
tile('Ellipse','<ellipse cx="16" cy="16" rx="13" ry="10.25" fill="white"/>','black');
tile('Rectangle',rect(3,6,26,20,'white'),'black');
tile('RoundedRectangle',rect(3,6,26,20,'white',5),'black');
tile('RoundedPolygon',shape('M12.5 6Q16 .2 19.5 6L28 21Q31 27 24 27H8Q1 27 4 21Z','white'),'black');

// A common studio sphere distinguishes diffuse, metallic and smoothness responses.
function sphere(metal, split) {
    const res=160, pixels=Buffer.alloc(res*res*3);
    const clamp=x=>Math.min(1,Math.max(0,x));
    const mix=(a,b,t)=>a.map((v,i)=>v+(b[i]-v)*t);
    for(let y=0;y<res;y++) for(let x=0;x<res;x++) {
        const u=(x+.5-res/2)/69, v=(res/2-y-.5)/69, r=u*u+v*v;
        let color=[33,37,43];
        if (r<=1) {
            const z=Math.sqrt(1-r), h=clamp(-.31*u+.47*v+.826*z), soft=split&&u<0;
            const light=clamp((-.45*u+.7*v+.53*z)*.8+.12);
            if (metal) {
                const a=2*v*z+.12+u*.16, ground=[255,174,76];
                color=a>0?mix([255,238,193],[149,75,21],clamp(a*1.42)):
                    mix([36,19,19],ground,clamp(-a*.94));
                color=mix(color,[255,255,244],Math.pow(h,42));
                color=mix(color,[255,247,199],Math.pow(1-z,2.1)*.86);
            } else {
                color=mix([8,33,49],[50,174,189],light);
                color=mix(color,[197,245,255],Math.pow(1-z,3)*.75);
                color=mix(color,[255,255,255],Math.pow(h,soft?6:85)*(soft ? .5 : 1));
            }
        }
        pixels.set(color.map(Math.round),3*(y*res+x));
    }
    return sharp(pixels,{raw:{width:res,height:res,channels:3}}).png().toBuffer();
}
async function material(name, metal, split) {
    const png=await sphere(metal,split);
    tile(name,'<image xmlns:xlink="http://www.w3.org/1999/xlink" xlink:href="data:image/png;base64,'+
        png.toString('base64')+'" width="32" height="32"/>'+(split?stroke('M16 2v28',ice,1.3):''));
}
function checker(x,y,n,size) {
    const s=size/n;
    return rect(x,y,size,size,muted)+repeat(n,j=>repeat(n,i=>(i+j)%2?'':rect(x+i*s,y+j*s,s,s,ice)));
}
function sampling() {
    // Sample the same 4x4 checker twice. Align bilinear stops with texel centers.
    function stops(id, vertical, colors) {
        const axis=vertical?'y2="1" x2="0"':'';
        return '<linearGradient id="'+id+'" '+axis+'>'+repeat(4,i=>'<stop offset="'+((i+.5)/4)+
            '" stop-color="'+(colors?colors[i%2]:'white')+'" stop-opacity="'+(colors?1:i%2)+'"/>')+'</linearGradient>';
    }
    const filtered = stops('a',true,[ice,muted])+stops('b',true,[muted,ice])+stops('weights',false)+
        '<mask id="blend">'+rect(0,0,32,32,ref('weights'))+'</mask>'+
        rect(0,0,32,32,ref('a'))+'<g mask="url(#blend)">'+rect(0,0,32,32,ref('b'))+'</g>';
    tile('SamplerState',checker(0,0,4,32)+clip('cut',shape('M0 32L32 0V32Z','white'),filtered)+stroke('M-1 33L33-1',gold,1.7));
    tile('CalculateLevelOfDetailTexture2D',checker(1,7,6,18)+checker(21,7,4,10)+checker(21,19,2,6)+
        rect(28.5,19,2.5,2.5,line)+arrow(4,28,20,0,gold));
    const grid=repeat(2,i=>stroke('M'+(i+1)*4+' 0v12M0 '+(i+1)*4+'h12',bg,1));
    tile('Triplanar',faces.map((d,i)=>shape(d,[green,red,blue][i],bg,1.1)).join('')+
        ['1 .54 -1 .54 16 2.55','1 .54 0 1.08 3.5 9.5','1 -.54 0 1.08 16.5 16.5']
        .map(m=>'<g transform="matrix('+m+')">'+grid+'</g>').join(''));
}

// Show deformation on a grid, then the controls on a skinned mesh and sprite.
function mesh() {
    const bend=(x,y)=>[3+x*26,4+y*15+8*Math.sin(x*Math.PI)];
    const strip=(x,y)=>[3+x*26,5+y*11+Math.min(x*21,10)+3*x*x];
    function lattice(f) {
        const row=y=>repeat(17,i=>(i?'L':'M')+f(i/16,y));
        const edge=row(0)+repeat(17,i=>'L'+f(1-i/16,1))+'Z';
        return shape(edge,'#274656',cyan,1.15)+repeat(2,j=>stroke(row((j+1)/3),line,1))+
            repeat(5,i=>stroke('M'+f((i+1)/6,0)+'L'+f((i+1)/6,1),line,1));
    }
    const joints=(points)=>stroke('M'+points.join('L'),gold,2.8)+points.map(p=>dot(...p,2.7,bg)+dot(...p,1.7,ice)).join('');
    tile('ComputeDeformation',lattice(bend)+arrow(16,3,0,13,gold));
    tile('LinearBlendSkinning',lattice(strip)+joints([[4,11],[16,21],[28,23]]));
    tile('SpriteSkinning',shape('M3 28Q-1 8 29 3Q30 29 3 28Z','#316958',green,1.4)+
        stroke('M12 20L11 12M19 14L26 15M8 24L17 24',green,1.2)+joints([[4,27],[16,15],[28,4]]));
}
function ui() {
    const glyph=['0011100','0110110','1100011','1100011','1111111','1100011','1100011'];
    tile('DefaultBitmapText',glyph.map((row,j)=>[...row].map((v,i)=>v==='1'?rect(4.45+i*3.36,4.45+j*3.36,3.15,3.15,cyan):'').join('')).join(''));
    const a='M5 26L14.5 6H17.5L27 26M10 18.7H22';
    tile('DefaultSDFText',stroke(a,'#274255',12)+stroke(a,'#287380',8)+stroke(a,cyan,5)+stroke(a,ice,2.6));
    tile('DefaultSolid',rect(3,3,26,26,cyan,1.5));
    tile('RenderType',rect(3,3,12,12,cyan,1)+ramp('gradient',[red,gold])+rect(17,3,12,12,ref('gradient'),1)+
        checker(3,17,4,12)+stroke('M18 28L23 18L28 28M20 25H26',ice,2));
    tile('IsForcedGamma',ramp('gray',['#171717','white'])+rect(0,0,32,32,ref('gray'))+
        stroke('M1 31L31 1',line,1)+stroke('M1 31Q2 10 31 1',bg,2.8)+stroke('M1 31Q2 10 31 1',green,1.4));
    tile('SubGraph',shape('M5 5H27V27H5Z','#2a3849',line,1.5)+stroke('M2 16H9M9 11H14L21 16H30M9 21H14L21 16',ice,1.4)+
        rect(8,8,5.5,6,cyan,1)+rect(8,18,5.5,6,cyan,1)+rect(19,13,5.5,6,gold,1)+dot(4.5,16,2,ice)+dot(27.5,16,2,ice));
    tile('CustomInterpolator',ramp('rg',[red,green])+
        '<linearGradient id="b" y2="1" x2="0"><stop stop-color="'+blue+'"/><stop offset="1" stop-color="'+blue+'" stop-opacity="0"/></linearGradient>'+
        shape('M3 27L16 4L29 27Z',ref('rg'))+shape('M3 27L16 4L29 27Z',ref('b'),ice,1.3)+
        [[3,27,red],[16,4,blue],[29,27,green]].map(([x,y,c])=>dot(x,y,3,bg)+dot(x,y,2.2,c)).join(''));
}

// Geometry inputs share a local tangent frame. The selected basis vector
// stays bright and extends beyond the patch, even in the 32 px catalog.
function geometryInputs() {
    const axes = [[12,7,red],[-12,7,green],[0,-15,blue]];
    const surface = shape('M1 18L16 10L31 18L16 26Z','#334658',line,1.2) +
        stroke('M6 15.33L21 23.33M11 12.67L26 20.67M6 20.67L21 12.67M11 23.33L26 15.33','#536a80',.8);
    ['TangentVector','BitangentVector','NormalVector'].forEach((kind,active) => {
        const [x,y,ink] = axes[active];
        const guides = axes.map(([dx,dy],i) => i===active ? '' :
            stroke('M16 18l'+dx*.72+' '+dy*.72,'#8392a2',1.2)).join('');
        const vector = '<g transform="translate(16 18) rotate('+Math.atan2(y,x)*180/Math.PI+')">'+
            shape('M0 -1.85H9V-5.4L17 0L9 5.4V1.85H0Z',ink,bg,.95)+'</g>';
        tile(kind,surface+guides+vector+dot(16,18,2.6,bg)+dot(16,18,1.5,ice));
    });
}

// The same RG coordinate ramp wraps around a sphere or fills a flat display.
function positionInputs() {
    const {abs,asin,atan2,exp,hypot,max,min,PI,sin,sqrt} = Math;
    const clamp = t => min(1,max(0,t));
    const background = [33,37,43], frame = [215,229,244], stand = [168,190,212];
    function raster(kind, sample) {
        const res = 256, pixels = Buffer.alloc(res*res*3);
        for (let j=0; j<res; j++) for (let i=0; i<res; i++) {
            const rgb = sample((i+.5)/8, (j+.5)/8);
            pixels.set(rgb.map(v=>Math.round(255*clamp(v/255))),3*(j*res+i));
        }
        art.set(kind,sharp(pixels,{raw:{width:res,height:res,channels:3}}));
    }
    raster('Position',(u,v)=>{
        const x = (u-16)/14.25, y = (16-v)/14.25, r = x*x+y*y;
        if (r>1) return background;
        const z = sqrt(1-r), light = 1-.44*(1-clamp(.85*z+.21*y-.14*x));
        const glint = 15*exp(-16*((x+.35)**2+(y-.54)**2)) + (1-z)**3*44;
        const uv = [.5+atan2(x,z)/PI*1.17, .5+asin(y)/PI*1.17, 0];
        return uv.map(t=>255*1.15*light*(.5+.5*sin((clamp(t)-.5)*PI))**.9+glint);
    });
    raster('ScreenPosition',(x,y)=>{
        const dx = abs(x-16), dy = abs(y-13.5);
        if (hypot(max(0,dx-13),max(0,dy-8.5))>2) {
            if ((dx<2 && y>=24 && y<28.5) || (dx<7 && y>=28 && y<30)) return stand;
            return background;
        }
        const u = .5+(x-16)/26.2, v = .5-(y-13.5)/17.2;
        return u<0 || u>1 || v<0 || v>1 ? frame : [255*u,255*v,0];
    });
}

// Texture samples retain the small mountain and sun motif from WhimTex.
function textureInputs() {
    const picture = rect(0,0,20,18,'#294b66')+dot(14.8,4.7,2.4,gold)+
        shape('M0 15L6 6L13 15V18H0Z','#419494')+
        shape('M6 18L14 9L20 16V18Z','#69d2bc');
    tile('SampleTexture2DArray',rect(9,2,21.5,19.5,cyan,1.5)+rect(10.5,3.5,18.5,16.5,muted)+
        rect(4,4.5,24,22,bg,1)+rect(5,5.5,21.5,19.5,'#69c5d0',1.5)+rect(6.5,7,18.5,16.5,muted)+
        rect(0,8,24,22,bg,1)+rect(1,9,22,20,ice,1)+'<g transform="translate(2 10)">'+picture+'</g>');
    // A translucent slice through a volume contrasts with a cubemap's outer shell.
    const glass = ramp('volume',['#5864c1','#39bccb','#99ead1'],true);
    const slice = ramp('slice',['#ffe594','#ff8862','#c654a6']);
    tile('SampleTexture3D',glass+slice+shape('M3 9L16 2L29 9V23L16 30L3 23Z',ref('volume'))+
        shape(faces[0],'#87b7ff')+shape(faces[2],'#3674ad')+
        shape('M3 19L16 26L29 19V23L16 30L3 23Z','#324da2')+
        shape('M.7 15L16 6.8L31.3 15L16 23.2Z',ref('slice'),'#ffddb3',1.1)+
        stroke('M3 10V22M29 10V22M16 16V29M3 9L16 16L29 9','#c6eeff',1));
    tile('SampleCubemap',shape(faces[0],'#86d7f5')+shape(faces[1],'#386d88')+shape(faces[2],'#274760')+
        dot(23.8,16.2,2.2,gold)+shape('M3 19L8 15L16 25V30L3 23Z','#60c7b6')+
        shape('M16 25L19 20L23 23L29 17V23L16 30Z','#3d9290')+
        stroke('M3 9L16 16L29 9M16 16V30',bg,1.25));
}

// A glossy material, diffuse sky/ground and an environment reflection use
// the same sphere projection so their different light responses are visible.
function lightSphere(kind, radius) {
    const res = 192, pixels = Buffer.alloc(res*res*3);
    const {sqrt,abs,pow,max,min,exp,hypot,sin,atan2} = Math;
    const clamp = n => min(1,max(0,n));
    const mix = (a,b,t) => a.map((v,i)=>v+(b[i]-v)*clamp(t));
    for (let j=0; j<res; j++) for (let i=0; i<res; i++) {
        const x = ((i+.5)/6-16)/radius, y = (16-(j+.5)/6)/radius;
        const r = x*x+y*y;
        let color = [33,37,43];
        if (r <= 1) {
            const z = sqrt(1-r), rim = pow(1-z,2);
            const rx = 2*x*z, ry = 2*y*z, rz = 2*z*z-1;
            if (kind==='UnityPBR') {
                const light = clamp(.47*z+.74*y-.52*x);
                color = mix([58,20,24],[255,145,47],pow(light,.85));
                color = mix(color,[255,142,48],clamp(-y-.32)*.9);
                const key = max(abs(rx+.6)/.43,abs(ry-.56)/.21);
                color = mix(color,[255,251,215],clamp(1.6-key)*clamp(2.8*rz));
                color = mix(color,[92,222,250],pow(clamp(.83*rx+.48*ry-.3*rz),8));
                color = mix(color,[255,231,178],rim);
            } else if (kind==='Ambient') {
                color = y>0 ? mix([222,233,236],[80,163,245],y) :
                    mix([222,233,236],[255,157,92],-y);
                color = mix(color,[78,87,107],(1-z)*.5);
            } else {
                const a = atan2(rx,rz);
                const horizon = -.10+.16*sin(4*a)+.12*sin(9*a+.3);
                color = mix([210,238,248],[46,99,164],ry);
                if (ry<horizon) color = mix([23,65,85],[66,180,174],clamp(1+ry)*.7);
                if (ry<-.25+.12*sin(5*a-1)) color = mix([13,31,52],[67,136,154],-ry);
                const sun = hypot(rx-.54,ry-.42);
                if (rz>0) color = mix(color,[255,210,119],exp(-sun*sun*15)+clamp(3-sun*14));
                color = mix(color,[188,232,252],rim);
            }
        }
        pixels.set(color.map(Math.round),3*(j*res+i));
    }
    return sharp(pixels,{raw:{width:res,height:res,channels:3}}).png().toBuffer();
}

async function lightingInputs() {
    async function ball(kind, radius, detail='') {
        const png = await lightSphere(kind,radius);
        tile(kind,'<image xmlns:xlink="http://www.w3.org/1999/xlink" xlink:href="data:image/png;base64,'+
            png.toString('base64')+'" width="32" height="32"/>'+detail);
    }
    await ball('UnityPBR',14.1);
    const bulbs = dot(6,5,3.2,gold)+dot(6,5,1.4,'#fff2c4')+
        dot(26,5,3.2,cyan)+dot(26,5,1.4,'#dfffff');
    const beams = ramp('warm',['#ffbf79','#583c2a'],true)+ramp('cool',['#66dcea','#214552'],true)+
        shape('M6 5L2 26H24Z',ref('warm'))+
        '<g opacity=".74">'+shape('M26 5L8 26H30Z',ref('cool'))+'</g>';
    tile('SceneLighting',beams+bulbs+
        '<ellipse cx="16" cy="26" rx="14" ry="2.5" fill="#5b7382"/>'+
        '<ellipse cx="16" cy="26" rx="8" ry="1.6" fill="#132432"/>'+
        ramp('lit',['#ffe19a','#bf8153','#394055','#3486a0','#a4fbff'])+
        '<radialGradient id="shade" cx=".48" cy=".14" r=".88">'+
        '<stop stop-opacity="0"/><stop offset=".52" stop-opacity=".07"/><stop offset="1" stop-color="#080819" stop-opacity=".8"/></radialGradient>'+
        dot(16,19,7.5,ref('lit'))+dot(16,19,7.5,ref('shade')));
    await ball('Ambient',10.3,
        stroke('M4 10Q16 -5 28 10','#81c3ff',1.9)+stroke('M4 22Q16 37 28 22',gold,1.9));
    // A lightmapped corner and colored bounce around a small white block.
    tile('BakedGI',ramp('wall',['#a54a2b','#ffbb70'])+
        ramp('back',['#65d9da','#186c7b'])+ramp('floor',['#f39565','#ffecc8','#6ccfd9'])+
        shape('M2 8L16 1V17L2 24Z',ref('wall'))+shape('M16 1L30 8V24L16 17Z',ref('back'))+
        shape('M2 24L16 17L30 24L16 31Z',ref('floor'))+
        shape('M5 23L14 18L24 22L14 27Z','#926550')+
        '<g transform="translate(8 10) scale(.53)">'+faces.map((d,i)=>shape(d,['#fffde5','#ffca96','#539697'][i])).join('')+'</g>');
    await ball('ReflectionProbe',12.5,stroke('M3 9V3H9M23 3H29V9M29 23V29H23M9 29H3V23',cyan,1.7));
}

async function bake() {
    await material('DielectricSpecular',false,false);
    await material('MetalReflectance',true,false);
    await material('Smoothness',false,true);
    sampling();
    mesh();
    ui();
    geometryInputs();
    positionInputs();
    textureInputs();
    await lightingInputs();
    const width=columns*cell, height=Math.ceil(art.size/columns)*cell;
    const entries=[], layers=[];
    for(const [kind,image] of art) {
        const left=entries.length%columns*cell, top=Math.floor(entries.length/columns)*cell;
        const input=await image.resize(size,size).removeAlpha()
            .extend({top:pad,right:pad,bottom:pad,left:pad,extendWith:'copy'}).png().toBuffer();
        layers.push({input,left,top});
        // Unity Rect uses a bottom-left origin and the version 2 width/height layout.
        entries.push({kind,uv:{serializedVersion:'2',x:(left+pad)/width,y:(height-top-pad-size)/height,
            width:size/width,height:size/height}});
    }
    await sharp({create:{width,height,channels:3,background:bg}}).composite(layers).removeAlpha()
        .png({compressionLevel:9}).toFile(path.join(folder,'WhimShader.png'));
    fs.writeFileSync(path.join(folder,'WhimShader.json'),JSON.stringify({entries},null,2)+'\n');
    console.log(entries.length+' tiles in '+width+' x '+height);
}
bake().catch(err=>{ console.error(err); process.exitCode=1; });
