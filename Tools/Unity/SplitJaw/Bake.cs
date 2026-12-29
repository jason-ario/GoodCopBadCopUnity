// Run through Unity Pipeline in Edit Mode only. Rebuild when a source head changes.
// Each lip chain runs left to right in head space, each chin chain ends behind the jaw.
// Based on the hand-animated seam in Tools/Unity/BestFriend/Pass2/Take.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using V = UnityEngine.Vector3;
using static UnityEngine.Mathf;

public static class SplitJawBaker
{
    const string Root = "Assets/_GoodCopBadCop/";
    const string Output = Root + "_Models/Split Jaw";
    static readonly (string name, int expected, int[] lip, int[] chin, float size)[] Profiles =
    {
        ("Tengiz Kakulia", 7660, new[]{3730,3727,3726,3728,3729,3739,3911,3909,3907}, new[]{3729,3725,3724,3694,3691,3688,3685,3684,3682,3680}, 1.176f),
        ("Sandro", 644, new[]{256,171,170,168,165,164,159,155}, new[]{165,166,286,152,153,110,111}, 1f),
        ("Nini", 216, new[]{76,74,72}, new[]{74,77,81,80,85,34,25}, .84f),
        ("Lasha", 212, new[]{35,41,36}, new[]{41,34,33,30,22,14}, .79f),
        ("Chichiko", 272, new[]{135,143,140,154,137}, new[]{140,141,136,127,123,122}, .86f)
    };

    public static string Bake(bool save)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Bake from the rest pose in Edit Mode.");
        var report = new List<string>();
        if (save && !AssetDatabase.IsValidFolder(Output))
            AssetDatabase.CreateFolder(Root + "_Models", "Split Jaw");

        foreach (var config in Profiles)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "_Prefabs/Characters/NPCs/Suspect_" + config.name + ".prefab");
            var actor = prefab.GetComponentsInChildren<Animator>(true).First(a => a.isHuman);
            var head = actor.GetBoneTransform(HumanBodyBones.Head);
            var skin = actor.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.sharedMesh &&
                r.sharedMesh.vertexCount == config.expected && r.sharedMaterial.name.ToLowerInvariant().Contains(config.name == "Tengiz Kakulia" ? "tengiz" : config.name == "Nini" ? "face" : "head"));
            var mesh = skin.sharedMesh;
            int bone = Array.IndexOf(skin.bones, head);
            if (bone < 0 || mesh.subMeshCount != 1 || mesh.blendShapeCount != 0 || mesh.uv.Length != config.expected)
                throw new InvalidOperationException("Unrecognized head on " + config.name);

            // Work in metres with the origin at the head, independent of FBX axis/scale.
            var toHead = Matrix4x4.TRS(head.position, actor.transform.rotation, V.one).inverse
                * head.localToWorldMatrix * mesh.bindposes[bone];
            V offset = toHead.MultiplyPoint3x4(mesh.vertices[config.chin[0]]) -
                new V(config.name == "Sandro" ? .00354f : 0f, -.008f, .182f) * config.size;
            var toFace = Matrix4x4.TRS(offset, Quaternion.identity, V.one * config.size).inverse * toHead;
            var variant = new Cut(mesh, config.lip, config.chin).Build(toFace, bone);
            variant.name = config.name + " Split Jaw";
            report.Add(variant.name + " " + variant.vertexCount + " vertices, " + variant.triangles.Length/3 + " triangles");
            if (save)
            {
                string path = Output + "/" + variant.name + ".asset";
                var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (existing == null)
                {
                    AssetDatabase.CreateAsset(variant, path);
                    continue;
                }
                EditorUtility.CopySerialized(variant, existing);
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssetIfDirty(existing);
            }
            UnityEngine.Object.DestroyImmediate(variant);
        }
        return string.Join("\n", report);
    }

    static float Ease(float a,float b,float t) => SmoothStep(0f, 1f, InverseLerp(a,b,t));

    sealed class Cut
    {
        readonly Mesh source;
        readonly int[] lip,chin,from,region,index;
        readonly int mid;
        public Cut(Mesh skin, int[] mouth, int[] cleft)
        {
            source = skin;
            lip = mouth;
            chin = cleft;
            mid = Array.IndexOf(lip,chin[0]);
            var verts=skin.vertices;
            var tris=skin.triangles;
            // The six UV cuts on Sandro's lips have coincident positions. Walk
            // the welded one-ring to choose a side, but copy the unmerged UVs.
            var rep=Enumerable.Range(0,verts.Length).ToArray();
            for(int i=0;i<verts.Length;i++)
                for(int j=0;j<i;j++)
                    if((verts[i]-verts[j]).sqrMagnitude<.00001f*.00001f){rep[i]=rep[j];break;}
            foreach(int node in lip.Concat(chin))
                for(int k=0;k<verts.Length;k++)
                    if((verts[k]-verts[node]).sqrMagnitude<.00001f*.00001f)rep[k]=node;
            var boundary=new Dictionary<(int,int),int>();
            for(int i=0;i<lip.Length-1;i++){
                boundary[(lip[i],lip[i+1])]=0;
                boundary[(lip[i+1],lip[i])]=i<mid?-1:1;
            }
            for(int i=0;i<chin.Length-1;i++){
                boundary[(chin[i],chin[i+1])]=1;
                boundary[(chin[i+1],chin[i])]=-1;
            }
            var fan=new Dictionary<(int,int),int>();
            for(int i=0;i<tris.Length;i+=3)
                for(int k=0;k<3;k++)
                    fan[(rep[tris[i+k]],rep[tris[i+(k+2)%3]])]=rep[tris[i+(k+1)%3]];
            var seams=new HashSet<int>(lip.Concat(chin));
            var endpoints=new[]{lip[0],lip[lip.Length-1],chin[chin.Length-1]};
            var split=new Dictionary<(int,int),int>();
            var src=new List<int>();var regions=new List<int>();
            index=new int[tris.Length];
            for(int i=0;i<tris.Length;i++){
                int id=tris[i],u=rep[id],side=2;
                bool free=seams.Contains(u)&&!endpoints.Contains(u);
                if(free){
                    int w=rep[tris[i-i%3+(i+1)%3]];int watch=20;
                    while(!boundary.TryGetValue((u,w),out side)){
                        if(--watch<0||!fan.TryGetValue((u,w),out w))
                            throw new InvalidOperationException("Unexpected jaw fan at vertex "+id);
                    }
                }else if(u==endpoints[0]||u==endpoints[1])side=3;
                else if(u==endpoints[2])side=4;
                if(!split.TryGetValue((id,side),out var n)){
                    n=src.Count;split[(id,side)]=n;src.Add(id);regions.Add(side);
                }
                index[i]=n;
            }
            // Bind the entire first ring on each side by adjacency. Side
            // must be invariant when the head turns or the texture seam moves
            // past x = 0. Remember duplicate UV vertices by welded identity.
            var attached=new Dictionary<int,int>();
            for(int t=0;t<index.Length;t+=3){
                for(int j=0;j<3;j++){
                    int side=regions[index[t+j]];
                    if(side>1)continue;
                    for(int k=0;k<3;k++){
                        int slot=index[t+k];if(regions[slot]!=2)continue;
                        int node=rep[src[slot]];
                        if(attached.TryGetValue(node,out int prev)&&prev!=side)attached[node]=2;
                        else attached[node]=side;
                    }
                }
            }
            for(int k=0;k<regions.Count;k++)
                if(regions[k]==2&&attached.TryGetValue(rep[src[k]],out int anchor))regions[k]=anchor;
            from=src.ToArray();region=regions.ToArray();
        }

        public Mesh Build(Matrix4x4 matrix, int head)
        {
            var inverse = matrix.inverse;
            var v = source.vertices.Select(matrix.MultiplyPoint3x4).ToArray();
            var uv = source.uv;
            var boneWeights = source.boneWeights;
            var normals = source.normals;
            var tangents = source.tangents;
            var weights = new List<BoneWeight>();
            var tex = new List<Vector2>();
            var tint = new List<Color32>();
            var rigid = new BoneWeight { boneIndex0 = head, weight0 = 1 };
            foreach (int i in from)
            {
                var q = v[i];
                // The newly exposed rim and all attached tissue share a rigid head anchor.
                // Preserve the painter's original neck weights outside the cut.
                // On single-mesh residents keep the chest and apron out of the jaw.
                float influence = q.y < -.22f ? 0f : Ease(.067f,.126f,q.z) * (1-Ease(.079f,.125f,Abs(q.x)));
                var weight = boneWeights[i];
                if (influence >= .999f || lip.Contains(i) || chin.Contains(i)) weight = rigid;
                else if (weight.boneIndex0 == head)
                {
                    weight.weight0 = Lerp(weight.weight0,1,influence);
                    weight.weight1 *= 1-influence;
                    weight.weight2 *= 1-influence;
                    weight.weight3 *= 1-influence;
                }
                weights.Add(weight);
                tex.Add(uv[i]);
                tint.Add(Color.white);
            }

            var result = new Mesh();
            V[] rest = null, originalNormals = null, wide = null, wideNormals = null;
            int[] topology = null;
            var bounds = source.bounds;
            foreach (float amount in new[] { .001f, .34f, .7f, 1f, 1f })
            {
                bool strain = wide != null;
                var pose = MakePose(v, amount, strain ? 1 : 0, inverse);
                var xyz = pose.positions;
                if (rest == null)
                {
                    rest = xyz;
                    topology = pose.interior;
                    foreach (Color c in pose.colors)
                    {
                        weights.Add(rigid);
                        tex.Add(Vector2.zero);
                        tint.Add(c);
                    }
                }
                if (rest.Length != xyz.Length || !topology.SequenceEqual(pose.interior))
                    throw new InvalidOperationException("A pose changed tooth topology");
                var sample = new Mesh { vertices = xyz, subMeshCount = 2 };
                sample.SetTriangles(index,0);
                sample.SetTriangles(topology,1);
                sample.RecalculateNormals();
                var normal = sample.normals;
                for (int i = 0; i < from.Length; i++)
                {
                    var q = v[from[i]];
                    float w = q.y < -.22f ? 0f : Ease(.07f,.13f,q.z) * (1-Ease(.012f,.06f,q.y))
                        * (1-Ease(.073f,.115f,Abs(q.x))) * Ease(.003f,.45f,amount);
                    normal[i] = V.Slerp(normals[from[i]], normal[i], w*.78f);
                }
                bounds.Encapsulate(sample.bounds);
                UnityEngine.Object.DestroyImmediate(sample);
                if (originalNormals == null)
                {
                    originalNormals = normal;
                    result.vertices = rest;
                    result.normals = normal;
                    result.SetUVs(0,tex);
                    result.SetColors(tint);
                    result.tangents = from.Select(i=>tangents[i]).Concat(
                        Enumerable.Repeat(new Vector4(1,0,0,1), xyz.Length-from.Length)).ToArray();
                    result.bindposes = source.bindposes;
                    result.boneWeights = weights.ToArray();
                    result.subMeshCount = 2;
                    result.SetTriangles(index,0);
                    result.SetTriangles(topology,1);
                    continue;
                }

                var displacements = new V[rest.Length];
                var turns = new V[rest.Length];
                for (int i = 0; i < rest.Length; i++)
                {
                    displacements[i] = xyz[i] - (strain ? wide[i] : rest[i]);
                    turns[i] = normal[i] - (strain ? wideNormals[i] : originalNormals[i]);
                }
                result.AddBlendShapeFrame(strain ? "Asymmetry" : "Open", amount * 100f, displacements, turns, null);
                if (amount == 1f) { wide = xyz; wideNormals = normal; }
            }
            result.bounds = bounds;
            return result;
        }

        (V[] positions, int[] interior, List<Color> colors) MakePose(V[] v, float gape, float tension, Matrix4x4 inverse)
        {
            var lips=lip;
            float y0=v[lips[mid]].y;
            float breath=tension, lag=-tension;
            V Place(int i,int region){
                var p=v[i];
                float x=p.x-v[lips[mid]].x,y=p.y,z=p.z,ax=Abs(x);
                float w=Ease(.073f,.15f,z)*(1-Ease(.069f,.119f,ax));
                if(y<-.22f||region==4||w<1e-4f)return p;
                if(region==3||i==lips[0]||i==lips[lips.Length-1])
                    return p+new V(.006f*Sign(x),.002f,-.003f)*gape;
                float depth=Clamp01((y0-y)/(.091f));
                if(region==2){
                    float line=y0-.0035f;
                    region=y>=line?0:x>-.001f?1:-1;
                }
                if(region==0){
                    float lift=1-Ease(y0+.003f,y0+.064f,y);
                    return p+new V(.13f*x,.0094f+.004f*ax/.069f,.0026f)*gape*w*lift;
                }
                float side=region;
                float phase=gape*(1-side*(1-gape)*.29f);
                float stroke=phase*(1+.037f*side*breath);
                float front=1-Ease(.009f,.084f,ax);
                float center=1-Ease(.004f,.069f,ax);
                float weight=w*(.81f+.19f*front);
                float jawWidth=(.028f+.018f*depth+.006f*side*lag)*(.22f+.78f*center);
                float drop=(.087f)*(.49f+.51f*front)+.006f*side*breath;
                return p+new V(side*(jawWidth+.008f*(1-front))*stroke,-drop*stroke,(.006f+depth*.019f+side*.005f*breath)*stroke)*weight;
            }
            var upper=lips.Select(i=>Place(i,0)).ToArray();
            var left=lips.Take(mid+1).Select(i=>Place(i,-1)).ToArray();
            var right=lips.Skip(mid).Select(i=>Place(i,1)).ToArray();
            var tearL=chin.Select(i=>Place(i,-1)).ToArray();
            var tearR=chin.Select(i=>Place(i,1)).ToArray();
            tearL[tearL.Length-1]=tearR[tearR.Length-1]=v[chin.Last()];

            var oral = Interior(upper,left,right,tearL,tearR,gape);
            var positions = from.Select((i,j)=>Place(i,region[j])).Concat(oral.points)
                .Select(inverse.MultiplyPoint3x4).ToArray();
            return (positions, oral.indices.Select(i=>i+from.Length).ToArray(), oral.colors);
        }

        static (List<V> points, List<int> indices, List<Color> colors) Interior(
            V[] upper,V[] left,V[] right,V[] tearL,V[] tearR,float gape)
        {
            var points=new List<V>(2400);var indices=new List<int>(9600);var colors=new List<Color>(2400);
            int Vertex(V p,Color color){int n=points.Count;points.Add(p);colors.Add(color);return n;}
            void Quad(int a,int b,int c,int d){
                indices.Add(a);indices.Add(b);indices.Add(c);
                indices.Add(a);indices.Add(c);indices.Add(d);
            }
            // Close the open edge with nested strips of actual tissue. They travel
            // with the lip vertices, including the independent motion at the chin.
            var outline=upper.Concat(right.Reverse().Skip(1)).Concat(tearR.Skip(1))
                .Concat(tearL.Reverse().Skip(1)).Concat(left.Reverse().Skip(1).Take(left.Length-2)).ToArray();
            var center=new V(0,(-.005f)-.052f*gape,.123f);
            int ring=outline.Length;
            var tint=new[]{new Color(.47f,.115f,.092f,.3f),new Color(.62f,.132f,.113f,.68f),
                new Color(.47f,.049f,.068f,.84f),new Color(.22f,.014f,.03f,.37f),
                new Color(.122f,.022f,.031f,.06f),new Color(.033f,.003f,.010f,0)};
            for(int row=0;row<tint.Length;row++){
                float t=new[]{0,.061f,.16f,.3f,.68f,1}[row];
                for(int i=0;i<ring;i++){
                    var p=V.Lerp(outline[i],center,t);
                    if(row==1)p.z+=(.0045f+.0018f*Sin(i*5.24f))*gape;
                    if(row==2)p.z+=(.0035f+.0021f*Sin(i*4.6f))*gape;
                    if(row==3)p.z-=.009f*gape;
                    int k=Vertex(p,tint[row]*(1+.165f*Sin(3.457f*i)));
                    int n=(i+1)%ring+row*ring;
                    if(row>0)Quad(k-ring,n-ring,n,k);
                }
            }
            V Arc(V[] path,float v){
                v=Clamp01(v);
                float len=0;
                for(int j=1;j<path.Length;j++)len+=V.Distance(path[j],path[j-1]);
                float d=v*len;
                for(int j=1;j<path.Length;j++){
                    float r=V.Distance(path[j],path[j-1]);
                    if(d<=r)return V.Lerp(path[j-1],path[j],d/Max(.0001f,r));
                    d-=r;
                }
                return path.Last();
            }
            // The lower split exposes a thin, recessed web of fascia between the
            // branches. Anchor it to both changing curves so the neck can still be
            // seen where the web has thinned away.
            for(int j=0;j<=12;j++){
                float v=j/12f;
                float along=v*(.295f);
                var a=Arc(tearL,along);
                var b=Arc(tearR,along);
                for(int i=0;i<=8;i++){
                    float u=i/8f;
                    float across=Sin(PI*u);
                    var q=V.Lerp(a,b,u);
                    q.z-=gape*(.005f*across+.002f);
                    if(v<.32f)q.z+=gape*.006f*(1-v/.32f)*across;
                    q.y+=gape*(.018f+.005f*Sin(11*u))*across*Pow(v,3);
                    var ridge=Pow(.5f+.5f*Sin(v*16+2*u),6);
                    var col=Color.Lerp(new Color(.092f,.011f,.019f,.01f),new Color(.43f,.082f,.054f,.38f),
                        .45f*ridge+.6f*(1-across)+.28f*v);
                    int n=Vertex(q,col);
                    if(i>0&&j>0)Quad(n-10,n-9,n,n-1);
                }
            }
            // Recess the base of the tongue behind the two lower tooth rows.
            // It spans the central notch when the two halves pull away.
            {
                for(int j=0;j<8;j++){
                    float v=j/7f;
                    for(int k=0;k<11;k++){
                        float u=k/10f;
                        var p=V.Lerp(tearL[0],tearR[0],u);
                        p.y+=(.043f-.051f*v)*gape;
                        p.z-=gape*(.017f- .015f*v+.004f*Cos(2*PI*u)+.0018f*Exp(-Pow((u-.5f)*10f,2)));
                        float light=Pow(Abs(Sin(v*PI)),2)*(.24f+.67f*Sin(PI*u));
                        var c=Color.Lerp(new Color(.116f,.013f,.022f,.04f),new Color(.398f,.047f,.068f,.48f),light);
                        int n=Vertex(p,c);
                        if(j>0&&k>0)Quad(n-12,n-11,n,n-1);
                    }
                }
            }
            const int around=6;
            void Band(int s,int l){
                if(l==0)return;
                for(int k=0;k<around;k++){
                    int i=s+k,j=s+(k+1)%around;
                    Quad(i-around,j-around,j,i);
                }
            }
            void Fang(V anchor,V axis,float width,float bend,float hue,int id,bool dark=false){
                var side=V.Cross(axis,V.forward).normalized;
                var curl=V.Cross(side,axis).normalized;
                var enamel=new Color(.817f+.122f*hue,.794f-.077f*hue,.728f-.092f*hue,.57f);
                var root=new Color(.5f,.112f,.103f,.75f);
                for(int k=0;k<=5;k++){
                    float v=k/5f;
                    V p=anchor+axis*v+side*(v*(1-v)*bend*3.6f)+V.forward*(v*(1-v)*.016f*gape);
                    var color=Color.Lerp(root,enamel,Clamp01((v+.04f)*3.25f))*(dark?.55f:1);
                    float rad=width*(.85f+.22f*Sin(PI*v))*(1-v*v*.98f);
                    int s=points.Count;
                    for(int j=0;j<around;j++){
                        float angle=j*2*PI/around+.079f*id+.23f*v;
                        var q=p+(side*Cos(angle)+curl*Sin(angle)*.87f)*rad*(1+.093f*Sin(j*9+id+k));
                        Vertex(q,color*(1+.089f*Sin(5*j+id)));
                    }
                    Band(s,k);
                }
            }
            float emerge=Max(.001f,Ease(.075f,.66f,gape));
            void RowOfTeeth(V[] path,float[] steps,float[] lengths,float[] offsets,float dir,int seed,bool deep=false){

                for(int i=0;i<steps.Length;i++){
                    int id=seed+i;
                    var p=Arc(path,steps[i]);
                    float fat=.0039f+.002f*(1+Sin(8.19f*id))*.5f;
                    float width=fat*emerge*(deep?.75f:1);
                    float length=lengths[i]*.001f*gape;
                    p.z-=.003f+(deep?.021f:.002f);
                    p.y+=dir*.003f*gape;
                    p.x-=p.x*.028f;
                    var axis=new V(offsets[i]*.001f*gape,dir*length,(.009f*Cos(id*3.1f)-.002f)*gape);
                    Fang(p,axis,width,Sin(9.06f*id)*.0044f*gape,.5f+.5f*Sin(3.41f*id),id,deep);
                }
            }
            RowOfTeeth(upper,new[]{.205f,.32f,.405f,.501f,.62f,.724f,.8f},
                new[]{20f,24,31,27,33,19,26},new[]{4f,9,-5,1,-3,2,-5},-1,65,true);
            RowOfTeeth(upper,new[]{.106f,.17f,.226f,.286f,.364f,.413f,.498f,.58f,.655f,.705f,.783f,.863f},
                new[]{13f,22,38,15,30,18,34,21,14,43,24,12},new[]{4f,5,9,2,-2,1,-4,5,-2,-6,-3,-4},-1,3);
            RowOfTeeth(left,new[]{.09f,.24f,.355f,.51f,.65f,.845f,.956f},
                new[]{10f,21,17,34,18,30,43},new[]{2f,6,1,9,1,6,12},1,21);
            RowOfTeeth(right,new[]{.037f,.197f,.33f,.45f,.619f,.736f,.901f},
                new[]{38f,17,23,29,13,26,11},new[]{-10f,-2,-7,1,-5,-5,-3},1,43);
            {
                // Little inward-facing teeth in the vertical cleft, with separate
                // phases on each branch so the lower jaw never looks like a ring.
                foreach(int sign in new[]{-1,1}){
                    for(int j=0;j<3;j++){
                        int seed=43+sign*11+j;
                        var p=Arc(sign<0?tearL:tearR,.054f+j*.104f+(sign>0?.041f:0));
                        p.z-=.003f;
                        Fang(p,new V(-sign*(.017f+.010f*Sin(seed*2.41f)),.008f+.014f*Cos(seed*5.2f),.0014f)*gape,
                            emerge*(.005f-.00047f*j),.002f*sign,.63f,seed);
                    }
                }
            }
            {
                for(int j=0;j<3;j++){
                    var a=Arc(upper,new[]{.227f,.645f,.765f}[j]);
                    var b=j==0?Arc(left,.71f):Arc(right,j==1?.27f:.73f);
                    a.z-=.003f;b.z-=.003f;
                    for(int k=0;k<=5;k++){
                        float v=k/5f;
                        var p=V.Lerp(a,b,v)+new V(.0055f*Sin(j*2),-.019f,.012f)*v*(1-v);
                        int start=points.Count;
                        float width=emerge*(.00052f+.0013f*Pow(2*v-1,4))*(j==1?.65f:1);
                        for(int q=0;q<around;q++){
                            float h=q*2*PI/around;
                            Vertex(p+new V(Cos(h),0,Sin(h))*width,new Color(.69f,.45f,.385f,1));
                        }
                        Band(start,k);
                    }
                }
            }
            return (points,indices,colors);
        }
    }
}
