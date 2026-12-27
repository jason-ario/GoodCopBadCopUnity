using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Animations;
using UnityEngine.Rendering.Universal;
using GoodCopBadCop.EnvironmentSystem;
using GoodCopBadCop.Infrastructure;
using VContainer;
using Object=UnityEngine.Object;
using B=UnityEngine.HumanBodyBones;
using V=UnityEngine.Vector3;
using static UnityEngine.Mathf;

// Standalone editor shoot. Run via Unity Pipeline script run in Main, in Play Mode.
public class CheckpointTake
{
    const string Root="Assets/_GoodCopBadCop/";
    static T Asset<T>(string path) where T:Object => AssetDatabase.LoadAssetAtPath<T>(Root+path);
    static GameObject Prefab(string name)=>Asset<GameObject>("_Prefabs/"+name+".prefab");
    static float Ease(float a,float b,float t)=>SmoothStep(0,1,InverseLerp(a,b,t));
    static float Beat(float t,float a,float b,float c,float d)=>Ease(a,b,t)*(1-Ease(c,d,t));
    readonly List<Object> garbage=new();
    GameObject stage;
    Camera cam;
    RenderTexture rt;
    Texture2D read;
    readonly List<Actor> cast=new();
    Actor g,partner,sister,ia,wraith,murat;
    Light glow;
    V home;
    GameObject chair,partnerChair;
    V chairBase;
    Light key,gateLight,counterBounce;

    GameObject Node(string name){
        var go=new GameObject(name){hideFlags=HideFlags.HideAndDontSave};
        go.transform.SetParent(stage.transform,false);
        return go;
    }
    class Actor
    {
        public Animator anim;
        public Transform root=>anim.transform;
        public Transform Bone(B b)=>anim.GetBoneTransform(b);
        public V Head=>Bone(B.Head).position+V.up*.104f;
        public V Hand(bool right)=>Bone(right?B.RightHand:B.LeftHand).position;
        public PlayableGraph graph;
        AnimationMixerPlayable mixer;
        readonly List<AnimationClipPlayable> clips=new();
        public Actor(GameObject stage,string name,string[] motions,bool secondPlayer=false,bool firstPerson=false,int variant=0)
        {
            var src=Prefab(name).GetComponentsInChildren<Animator>(true).Where(a=>a.isHuman).ElementAt(variant);
            bool player=name=="Game Systems/Player";
            if(player){
                var appearance=src.GetComponentInChildren<PlayerAppearanceController>(true);
                if(firstPerson)src=src.GetComponentsInChildren<Animator>(true).First(a=>a.name=="Giorgi Arms");
                var model=firstPerson?src.transform:src.GetComponentsInChildren<Transform>(true).First(x=>x.name=="Giorgi 1");
                // Keep only the third-person skeleton and clothing. Never run player components.
                var map=new Dictionary<Transform,Transform>();
                Transform Copy(Transform tr){
                    if(map.TryGetValue(tr,out var copy))return copy;
                    var parent=tr==model?stage.transform:Copy(tr.parent);
                    var o=new GameObject(tr.name).transform;
                    o.SetParent(parent,false);o.localPosition=tr.localPosition;o.localRotation=tr.localRotation;
                    o.localScale=tr.localScale;map.Add(tr,o);return o;
                }
                anim=Copy(model).gameObject.AddComponent<Animator>();
                anim.avatar=src.avatar;
                var look=new SerializedObject(appearance);
                bool Listed(string key,GameObject part){
                    var objects=look.FindProperty(key);
                    return Enumerable.Range(0,objects.arraySize).Any(i=>objects.GetArrayElementAtIndex(i).objectReferenceValue==part);
                }
                bool Second(GameObject part)=>secondPlayer&&Listed("_player2Objects",part);
                foreach(var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true)){
                    if(r.transform.parent!=model||secondPlayer&&Listed("_player1Objects",r.gameObject))continue;
                    if(!Second(r.gameObject)&&(!r.enabled||!r.gameObject.activeSelf))continue;
                    var copy=Copy(r.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
                    copy.sharedMesh=r.sharedMesh;copy.sharedMaterials=r.sharedMaterials;
                    copy.bones=r.bones.Select(b=>b?Copy(b):null).ToArray();copy.rootBone=Copy(r.rootBone);
                }
                if(firstPerson){
                    foreach(var tr in model.GetComponentsInChildren<Transform>(true))
                        if(tr.name=="Flashlight (1)"||tr.name=="ID_card"||tr.name=="Stamp_Green")Copy(tr);
                }else{
                var hat=model.GetComponentsInChildren<Transform>(true).First(x=>x.name=="Inspection Hat");
                foreach(var r in model.GetComponentsInChildren<MeshRenderer>(true)){
                    if(!r.transform.IsChildOf(hat)&&!Second(r.gameObject))continue;
                    var o=Copy(r.transform).gameObject;
                    o.AddComponent<MeshFilter>().sharedMesh=r.GetComponent<MeshFilter>().sharedMesh;
                    o.AddComponent<MeshRenderer>().sharedMaterials=r.sharedMaterials;
                }
                }
            }else anim=Object.Instantiate(src,stage.transform);
            root.localScale=src.transform.lossyScale;
            root.gameObject.SetActive(true);
            foreach(var t in root.GetComponentsInChildren<Transform>(true))t.gameObject.layer=0;
            foreach(var b in root.GetComponentsInChildren<Behaviour>(true))if(b!=anim)b.enabled=false;
            foreach(var r in root.GetComponentsInChildren<Renderer>(true)){
                if(r is SkinnedMeshRenderer sk && r.transform.parent==root && r.name!="Guts"){
                    sk.updateWhenOffscreen=true;
                    sk.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
                }else r.enabled=player;
            }
            anim.runtimeAnimatorController=null;
            anim.enabled=true;anim.applyRootMotion=false;anim.cullingMode=AnimatorCullingMode.AlwaysAnimate;
            graph=PlayableGraph.Create(name);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            mixer=AnimationMixerPlayable.Create(graph,motions.Length);
            AnimationPlayableOutput.Create(graph,"Performance",anim).SetSourcePlayable(mixer);
            foreach(string m in motions){
                var clip=AssetDatabase.LoadAllAssetsAtPath(Root+(firstPerson?"_Umotion Projects/Umotion Animations/":"_Animations/Character Animations/")+m).OfType<AnimationClip>().First(a=>!a.name.StartsWith("__"));
                var play=AnimationClipPlayable.Create(graph,clip);
                play.SetApplyFootIK(false);play.SetSpeed(0);
                graph.Connect(play,0,mixer,clips.Count);clips.Add(play);
            }
            graph.Play();
        }
        public void Pose(V pos,float yaw,float t,float blend=0,float second=0,bool seat=false,int alt=1){
            root.SetPositionAndRotation(pos,Quaternion.Euler(0,yaw,0));
            for(int i=0;i<clips.Count;i++){
                var p=clips[i];p.SetTime(Repeat(i==0?t:second,p.GetAnimationClip().length));
                mixer.SetInputWeight(i,i==0?1-blend:i==alt?blend:0);
            }
            graph.Evaluate(0);
            var pivot=seat?Bone(B.Hips).position:(Bone(B.LeftFoot).position+Bone(B.RightFoot).position)*.5f;
            root.position+=new V(pos.x-Bone(B.Hips).position.x,pos.y-pivot.y+(seat?0:.13f),pos.z-Bone(B.Hips).position.z);
        }
        public void Turn(B bone,float pitch,float yaw,float roll){
            var q=root.rotation;
            Bone(bone).rotation=q*Quaternion.Euler(pitch,yaw,roll)*Quaternion.Inverse(q)*Bone(bone).rotation;
        }
        public void Reach(bool right,V target,float weight){
            var a=Bone(right?B.RightUpperArm:B.LeftUpperArm);
            var e=Bone(right?B.RightLowerArm:B.LeftLowerArm);
            var h=Bone(right?B.RightHand:B.LeftHand);
            var goal=V.Lerp(h.position,target,weight);
            float x=V.Distance(a.position,e.position),y=V.Distance(e.position,h.position);
            var d=(goal-a.position).normalized;
            float len=Clamp(V.Distance(a.position,goal),Abs(x-y)+.001f,x+y-.002f);
            var pole=V.ProjectOnPlane(root.TransformDirection(right?.67f:-.67f,-1,-.35f),d).normalized;
            float along=(x*x-y*y+len*len)/(2*len);
            var elbow=a.position+d*along+pole*Sqrt(Max(0,x*x-along*along));
            a.rotation=Quaternion.FromToRotation(e.position-a.position,elbow-a.position)*a.rotation;
            e.rotation=Quaternion.FromToRotation(h.position-e.position,goal-e.position)*e.rotation;
        }
    }
    readonly Dictionary<SkinnedMeshRenderer,Mesh> skins=new();
    void Setup(int width){
        stage=new GameObject("Best friend • temporary shoot"){hideFlags=HideFlags.HideAndDontSave};
        stage.SetActive(false);
        cam=Node("Lens").AddComponent<Camera>();
        var source=Camera.main;
        cam.CopyFrom(source);cam.enabled=false;cam.nearClipPlane=.025f;
        cam.cullingMask|=1;
        var data=cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing=true;data.volumeLayerMask=source.GetUniversalAdditionalCameraData().volumeLayerMask;
        rt=new RenderTexture(width,width*16/9,24);read=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        cam.targetTexture=rt;cam.aspect=9f/16;cam.usePhysicalProperties=false;cam.ResetProjectionMatrix();
        const string idle="Breathing Idle.anim", sit="Sitting Idle (1).fbx";
        Actor Player(bool alt)=>new Actor(stage,"Game Systems/Player",new[]{sit,idle},alt);
        Actor Citizen(string name,string pose=idle,int version=0)=>new Actor(stage,"Characters/NPCs/Suspect_"+name,
            new[]{pose,version==0?"Walking.anim":"Zombie Run.fbx"},variant:version);
        cast.Add(g=Player(false));
        cast.Add(partner=Player(true));
        cast.Add(sister=Citizen("Nini",idle));
        cast.Add(murat=Citizen("Sandro",idle));
        cast.Add(wraith=new Actor(stage,"Characters/NPCs/Suspect_Ia",new[]{"Falling Back Death.fbx",idle},variant:1));
        cast.Add(ia=Citizen("Tina",idle));
        Gear();
        glow=Node("Edge").AddComponent<Light>();glow.range=3.4f;
        var location=new V(0,0,0);
        home=location;
        if(Physics.Raycast(location+V.up*6,V.down,out var ground,10f))home.y=ground.point.y;
        var warm=Node("Desk practical").AddComponent<Light>();
        warm.transform.position=new V(1.9f,3.08f,-12.37f);warm.range=3.3f;warm.color=new Color(1,.72f,.44f);warm.intensity=1.5f;
        var rim=Node("Amber interior").AddComponent<Light>();
        rim.transform.position=new V(.68f,2.5f,-13.62f);rim.range=3.35f;rim.color=new Color(1,.57f,.28f);rim.intensity=1.7f;
        // Use the booth chair's authored mesh transform without live interaction components.
        var seat=Prefab("Interactables/Office Chair");
        var model=seat.GetComponentInChildren<MeshFilter>();
        chair=Node("Giorgi's chair");
        chair.AddComponent<MeshFilter>().sharedMesh=model.sharedMesh;
        chair.AddComponent<MeshRenderer>().sharedMaterials=model.GetComponent<MeshRenderer>().sharedMaterials;
        chair.transform.SetPositionAndRotation(new V(1.82f,0,-11.95f)+model.transform.position-seat.transform.position,model.transform.rotation);
        chair.transform.localScale=model.transform.lossyScale;
        chairBase=chair.transform.position;
        partnerChair=Object.Instantiate(chair,stage.transform);
        int j=0;
        foreach(var stamp in Object.FindObjectsByType<InkStamp>().OrderBy(o=>o.transform.position.x).Take(3)){
            // In Quick Play the gameplay slot may disable the pad or use a hidden layer.
            foreach(var part in stamp.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name=="Ink"||r.name=="Plane (12)")){
                var pad=Node(part.name+" in tray");
                pad.transform.SetPositionAndRotation(part.transform.position,part.transform.rotation);
                pad.transform.localScale=part.transform.lossyScale;
                pad.AddComponent<MeshFilter>().sharedMesh=part.GetComponent<MeshFilter>().sharedMesh;
                pad.AddComponent<MeshRenderer>().sharedMaterials=part.sharedMaterials;
            }
            var art=stamp.GetComponentsInChildren<MeshRenderer>(true).First(r=>r.name=="Stamp");
            var handle=Node("Stamp"); if(j==0)green=handle.transform; if(j==2)red=handle.transform;
            handle.transform.SetPositionAndRotation(art.transform.position,art.transform.rotation);
            handle.transform.localScale=art.transform.lossyScale;
            handle.AddComponent<MeshFilter>().sharedMesh=art.GetComponent<MeshFilter>().sharedMesh;
            handle.AddComponent<MeshRenderer>().sharedMaterial=Asset<Material>("_Models/ink-pad-and-rubber-stamp/source/"+new[]{"Green stampl 2","Yellow Stamp","Red Stamp"}[j++]+".mat");
        }
        foreach(var x in new[]{7.32f,9.96f,12.72f}){
            var fill=Node("Lane practical").AddComponent<Light>();
            fill.transform.position=new V(x-1.32f,2.86f,-8.51f);fill.range=2.95f;fill.intensity=1.4f;
        }
        counterBounce=Node("Counter bounce").AddComponent<Light>();
        counterBounce.color=new Color(1,.81f,.61f);
        counterBounce.transform.position=new V(1.89f,1.91f,-10.85f);
        counterBounce.range=1.85f;
        gateLight=Node("Gate fill").AddComponent<Light>();
        gateLight.transform.position=new V(-2.65f,2.9f,-8.73f);
        gateLight.color=new Color(.83f,.92f,1);gateLight.range=2.6f;
        key=Node("Queue fill").AddComponent<Light>();key.range=4;key.color=new Color(.83f,.92f,1);
        ShaderUtil.allowAsyncCompilation=false;
        stage.SetActive(true);
        foreach(var r in stage.GetComponentsInChildren<SkinnedMeshRenderer>()){
            if(!r.enabled)continue;
            r.forceRenderingOff=true;
            var m=new Mesh();skins.Add(r,m);garbage.Add(m);
            var skin=Node("Surface");
            skin.transform.SetParent(r.transform,false);
            skin.transform.localScale=V.one/r.transform.lossyScale.x;
            skin.AddComponent<MeshFilter>().sharedMesh=m;
            skin.AddComponent<MeshRenderer>().sharedMaterials=r.sharedMaterials;
        }
        greenStart=green.position;
        // Restore source resolution on the temporary actors only.
        var sourceMaps=new Dictionary<string,Texture2D>();
        var copies=new Dictionary<Material,Material>();
        foreach(var r in stage.GetComponentsInChildren<MeshRenderer>(true)){
            if(r.name=="Evidence")continue;
            var mats=r.sharedMaterials;
            for(int i=0;i<mats.Length;i++){
                var m=mats[i];
                if(!m||!(m.mainTexture is Texture2D src))continue;
                string path=AssetDatabase.GetAssetPath(src);
                if(!new[]{".png",".jpg",".jpeg"}.Contains(Path.GetExtension(path).ToLowerInvariant())||!File.Exists(path))continue;
                if(!sourceMaps.TryGetValue(path,out var tex)){
                    tex=new Texture2D(2,2,TextureFormat.RGBA32,true);garbage.Add(tex);
                    if(!tex.LoadImage(File.ReadAllBytes(path),true))continue;
                    tex.filterMode=FilterMode.Trilinear;tex.anisoLevel=12;tex.mipMapBias=-.48f;
                    tex.wrapMode=src.wrapMode;sourceMaps[path]=tex;
                }
                if(!copies.TryGetValue(m,out var copy)){
                    copy=new Material(m);garbage.Add(copy);copy.mainTexture=tex;copies[m]=copy;
                }
                mats[i]=copy;
            }
            r.sharedMaterials=mats;
        }
        foreach(var a in cast){a.Pose(V.zero,0,0);basis[a]=Quaternion.Inverse(a.Bone(B.Head).rotation);}
        redBase=red.position;
    }
    // Camera offsets are relative to the face, looking toward the yard at positive Z.
    void Frame(V aim,V offset,float fov,float roll=0){
        cam.transform.position=aim+offset;
        cam.transform.LookAt(aim);cam.transform.Rotate(0,0,roll);
        cam.fieldOfView=fov;
    }
    static readonly V mark=new V(1.82f,-.11f,-9.22f);
    Transform green;
    V greenStart;
    static void Direct(Actor a,bool right,V dir,V across){
        var h=a.Bone(right?B.RightHand:B.LeftHand);
        var m=a.Bone(right?B.RightMiddleProximal:B.LeftMiddleProximal);
        var index=a.Bone(right?B.RightIndexProximal:B.LeftIndexProximal);
        var little=a.Bone(right?B.RightLittleProximal:B.LeftLittleProximal);
        if(!m||!index||!little)return;
        var basis=Quaternion.LookRotation(m.position-h.position,index.position-little.position);
        h.rotation=Quaternion.LookRotation(dir,across)*Quaternion.Inverse(basis)*h.rotation;
    }
    // All performance cues are in 30 fps frames, aligned with the final read.
    int f;
    float E(float a,float b)=>Ease(a,b,f);
    float P(float a,float b,float c,float d)=>Beat(f,a,b,c,d);
    float Tap(float hit)=>P(hit-9,hit-3,hit-2,hit)+.21f*P(hit,hit+1.6f,hit+2,hit+5);
    void See(V eye,V aim,float focal,float roll=0)=>Frame(aim,eye-aim,focal,roll);
    static void Lit(Light l,V p,float strength,float r,float g,float b){
        l.transform.position=p;l.intensity=strength;l.enabled=strength>0;l.color=new Color(r,g,b);
    }
    static void Show(Actor a,V pos,float yaw,float clock,float mix=0,float second=0,bool seat=false){
        a.root.gameObject.SetActive(true);
        a.Pose(pos,yaw,clock,mix,second,seat);
    }
    static void Fingers(Actor a,bool right,V dir,V inward,float curl,bool index=false){
        var start=right?B.RightIndexProximal:B.LeftIndexProximal;
        dir.Normalize();
        inward=V.ProjectOnPlane(inward,dir).normalized;
        for(int i=0;i<4;i++){
            var joint=a.Bone(start+i*3);
            var mid=a.Bone(start+i*3+1);
            var tip=a.Bone(start+i*3+2);
            if(!joint||!mid||!tip)continue;
            var forward=(dir+V.Cross(inward,dir)*((right?1:-1)*(1.5f-i)*.061f)).normalized;
            float bend=i==0&&index?0:curl*(.94f+i*.031f);
            var aim=V.Slerp(forward,inward,bend);
            var axis=V.Cross(forward,inward).normalized;
            joint.rotation=Quaternion.FromToRotation(mid.position-joint.position,aim)*joint.rotation;
            mid.rotation=Quaternion.FromToRotation(tip.position-mid.position,Quaternion.AngleAxis(177*bend,axis)*forward)*mid.rotation;
            tip.rotation=Quaternion.AngleAxis(38*bend,axis)*tip.rotation;
        }
    }
    static void Hand(Actor a,bool right,V target,V dir,V across,V inward,float curl,bool index=false,float w=1){
        a.Reach(right,target,w);
        var h=a.Bone(right?B.RightHand:B.LeftHand);
        var from=h.rotation;
        Direct(a,right,dir,across);
        h.rotation=Quaternion.Slerp(from,h.rotation,w);
        Fingers(a,right,dir,inward,curl,index);
    }
    readonly Dictionary<Renderer,Material[]> old=new();
    readonly Dictionary<Actor,Quaternion> basis=new();
    Transform red;V redBase;
    GameObject[] guns=new GameObject[2];
    Light[] flash=new Light[2];
    Transform jaw,bug;readonly Transform[] burst=new Transform[2];
    Material gum,ivory,inside,skin;
    void White(){
        var sh=ShaderUtil.CreateShaderAsset(File.ReadAllText("Tools/Unity/BestFriend/Porcelain.shader"));
        garbage.Add(sh);
        var library=new Dictionary<Material,Material>();
        foreach(var r in Object.FindObjectsByType<MeshRenderer>()){
            if(!r.enabled||r.forceRenderingOff||r.transform.IsChildOf(stage.transform)||r.GetComponentInParent<InkStamp>()||r.name=="Normal Glass")continue;
            var original=r.sharedMaterials;var list=r.sharedMaterials;bool changed=false;
            for(int i=0;i<list.Length;i++){
                var m=list[i];if(!m||m.renderQueue>2500||m.shader.name.Contains("Fog")||m.shader.name.Contains("Skybox"))continue;
                if(!library.TryGetValue(m,out var copy)){
                    copy=new Material(sh);garbage.Add(copy);library[m]=copy;
                    var id=m.HasProperty("_BaseMap")?"_BaseMap":m.HasProperty("_MainTex")?"_MainTex":null;
                    if(id!=null&&m.GetTexture(id) is Texture2D tex){
                        copy.SetTexture("_Paper",tex);copy.SetTextureScale("_Paper",m.GetTextureScale(id));copy.SetTextureOffset("_Paper",m.GetTextureOffset(id));
                    }
                    copy.SetFloat("_Shade",m.name.ToLower().Contains("fence")?.36f:m.name=="floor and rims"?.52f:m.name=="main walls"?.85f:1);
                }
                list[i]=copy;changed=true;
            }
            if(changed){old[r]=original;r.sharedMaterials=list;}
        }
        cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=new Color(.57f,.57f,.57f);
    }
    Material Paint(float r,float g,float b){
        var m=new Material(Shader.Find("Universal Render Pipeline/Lit"));garbage.Add(m);
        m.SetColor("_BaseColor",new Color(r,g,b));m.SetFloat("_Smoothness",.31f);return m;
    }
    Transform Form(Transform parent,Material mat,V pos,V size,float taper=0){
        var o=Node("Anatomy").transform;o.SetParent(parent,false);
        var mesh=new Mesh();garbage.Add(mesh);
        var vs=new List<V>();var tr=new List<int>();
        for(int j=0;j<=10;j++)for(int i=0;i<=18;i++){
            float a=i*PI/9,b=j*PI/10;
            float d=Sin(b)*(1-taper*Cos(b));
            vs.Add(new V(d*Cos(a),Cos(b),d*Sin(a)));
            int k=j*19+i;
            if(i<18&&j<10)tr.AddRange(new[]{k,k+1,k+19,k+1,k+20,k+19});
        }
        mesh.SetVertices(vs);mesh.SetTriangles(tr,0);mesh.RecalculateNormals();
        o.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
        o.gameObject.AddComponent<MeshRenderer>().sharedMaterial=mat;
        o.localPosition=pos;o.localScale=size;return o;
    }
    void Gear(){
        for(int i=0;i<2;i++){
            guns[i]=Object.Instantiate(Prefab("Weapons/Machine gun 2/Machine Gun 2"),stage.transform);
            flash[i]=Node("Gun flash").AddComponent<Light>();flash[i].range=3;
        }
        gum=Paint(.36f,.015f,.022f);ivory=Paint(.65f,.60f,.56f);inside=Paint(.071f,.003f,.009f);skin=Paint(.67f,.35f,.32f);
        jaw=Node("Split").transform;
        Form(jaw,gum,V.zero,new V(.111f,.14f,.047f));
        Form(jaw,inside,new V(0,0,.014f),new V(.1f,.123f,.044f));
        for(int side=-1;side<=1;side+=2){
            for(int k=0;k<2;k++)for(int i=-5;i<=5;i++){
                float x=(i+.26f*k*side)/5.5f;
                float y=Sqrt(1-x*x);
                float len=.023f+.013f*Cos(i*2.4f+k*3+side)+.009f*y;
                var tooth=Form(jaw,ivory,new V(x*(.092f-k*.009f),side*(y*.107f-len*.54f-.019f*k),.058f-.012f*k-.014f*x*x),
                    new V(.0078f-.001f*k,len,.009f),.86f);
                tooth.localRotation=Quaternion.Euler(0,0,(side>0?180:0)-side*x*21+8*Sin(i*4));
            }
            for(int i=-3;i<=3;i++){
                float y=i*.022f;
                var lip=Form(jaw,gum,new V(side*(.096f-y*y*2),y,.033f),new V(.014f,.031f,.016f));
                lip.localRotation=Quaternion.Euler(0,0,side*y*287);
            }
        }
        var hot=Paint(1,.52f,.062f);hot.EnableKeyword("_EMISSION");hot.SetColor("_EmissionColor",new Color(6,2,.19f));
        for(int i=0;i<2;i++){
            burst[i]=Node("Muzzle flare").transform;
            for(int j=0;j<7;j++){
                var ray=Form(burst[i],hot,V.zero,new V(.019f,.125f+.06f*Sin(j*2),.019f),.56f);
                ray.localRotation=Quaternion.Euler(10*j,5*j,360f*j/7);
                ray.localPosition=ray.up*.044f;
            }
            Form(burst[i],hot,new V(0,0,.19f),new V(.008f,.008f,.28f));
        }
        bug=Node("Larva").transform;
        for(int i=0;i<10;i++)Form(bug,skin,V.zero,V.one);
    }
    Quaternion Axis(Actor a)=>a.Bone(B.Head).rotation*basis[a];
    void Bite(Actor a,float amount){
        if(amount<=.01f)return;
        jaw.gameObject.SetActive(true);var q=Axis(a);
        jaw.SetPositionAndRotation(a.Bone(B.Head).position+q*new V(0,.009f-.097f*amount,.155f),q);
        jaw.localScale=new V(.53f+.32f*amount,amount*.82f,.78f);
    }
    Actor host;
    void Conform(){
        if(!bug.gameObject.activeSelf)return;
        var depth=Enumerable.Repeat(-1f,10).ToArray();
        var samples=Enumerable.Range(0,10).Select(k=>bug.GetChild(k).localPosition).ToArray();
        foreach(var pair in skins){
            if(!pair.Key.transform.IsChildOf(host.root))continue;
            var m=pair.Value;
            var matrix=bug.worldToLocalMatrix*pair.Key.transform.Find("Surface").localToWorldMatrix;
            var vs=m.vertices;var idx=m.triangles;
            for(int i=0;i<vs.Length;i++)vs[i]=matrix.MultiplyPoint3x4(vs[i]);
            for(int i=0;i<idx.Length;i+=3){
                var a=vs[idx[i]];if(a.z<-.02f||a.z>.32f||Abs(a.x)>.18f||Abs(a.y)>.22f)continue;
                var b=vs[idx[i+1]]-a;var c=vs[idx[i+2]]-a;
                float d=b.x*c.y-b.y*c.x;if(Abs(d)<1e-9f)continue;
                for(int j=0;j<10;j++){
                    var r=samples[j]-a;
                    float u=(r.x*c.y-r.y*c.x)/d,v=(b.x*r.y-b.y*r.x)/d;
                    if(u>=0&&v>=0&&u+v<=1){
                        float z=a.z+b.z*u+c.z*v;
                        if(z<.208f)depth[j]=Max(depth[j],z);
                    }
                }
            }
        }
        for(int j=0;j<10;j++){
            var piece=bug.GetChild(j);var p=samples[j];
            p.z=depth[j]-.005f;piece.localPosition=p;piece.gameObject.SetActive(depth[j]>.012f);
        }
    }
    void Worm(Actor a,float t,float amount){
        if(amount<=.01f)return;
        host=a;bug.gameObject.SetActive(true);
        var q=Axis(a);bug.SetPositionAndRotation(a.Bone(B.Head).position,q);
        for(int j=0;j<10;j++){
            var seg=bug.GetChild(j);
            float v=j/9f,phase=9*t-v*5;
            float y=.067f+.027f*Sin(t*3-.43f*v)-.066f*v;
            float x=-.065f+.013f*Sin(phase*.81f);
            if(a==partner){x+=.002f;y+=.010f;} float z=.114f+.46f*(x+.06f);
            seg.localPosition=new V(x,y,z);
            seg.localScale=new V(.0098f,.011f,.011f)*amount*(1+.21f*Sin(phase*2)-.51f*v*v);
        }
    }

    void Crew(float t,bool intro=false){
        chair.transform.position=chairBase+V.left*.78f;
        partnerChair.transform.position=chairBase+V.right*.78f;
        Show(g,new V(1.04f,.91f,-12.14f),0,t*.65f,0,0,true);
        Show(partner,new V(2.60f,.91f,-12.14f),-8,t*.68f+.42f,0,0,true);
        float turn=E(684,744),tremor=Sin(t*39)*P(690,738,854,918);
        g.Turn(B.Spine,6+Sin(t*4),9*turn,1);g.Turn(B.Head,-14+4*Sin(t*5),intro?15-27*E(81,100):49*turn,-6);
        partner.Turn(B.Spine,8+2*Sin(t*4)+2*tremor,-22*turn,2+Sin(t*6));
        partner.Turn(B.Head,-12+5*Sin(t*5)+2*tremor,-48*turn+23*E(1318,1374),-4-9*turn);
        foreach(bool right in new[]{true,false}){
            int k=right?1:-1;
            Hand(g,right,new V(1.04f+.34f*k,1.42f,-11.4f),V.forward,V.left*k,V.down,.16f);
            var rest=new V(2.6f+.36f*k-.23f*turn,1.42f,-11.4f-.04f*turn);
            if(!right && (f>=679&&f<910 || f>=1300)){
                float lower=E(681,721);
                rest=V.Lerp(rest,new V(2.04f,1.08f,-11.67f),lower);
                partner.Turn(B.LeftShoulder,18*lower,20*lower,17*lower);
            }
            Hand(partner,right,rest,V.forward,V.left*k,V.down,.16f);
        }
        if(intro){
            var amount=P(65,75,92,105);
            Hand(partner,false,partner.Head+new V(-.184f,-.157f+.026f*Sin(30*t),.158f),V.up,V.left,V.right,.24f,true,amount);
            Worm(partner,t,amount);
            Hand(g,true,g.Head+new V( .16f,-.179f+.05f*Sin(7*t),.414f),new V(-.32f,.53f,1),V.up,V.left,.71f,true,P(72,89,101,117));
        }
    }
    void Fire(float t){
        var at=mark+V.forward*.53f;float drop=E(3,22);
        Show(wraith,at,180,Min(.94f,t*1.57f+.025f));
        wraith.Turn(B.Chest,-19*P(1,6,7,15),18*drop,7*drop);
        var center=V.Lerp(wraith.Head,wraith.Bone(B.Chest).position,.54f);
        float hit=(f%4<2&&f<15)?1:0;
        for(int i=0;i<2;i++){
            int side=i*2-1;var gun=guns[i].transform;gun.gameObject.SetActive(true);
            var muzzle=at+new V( .214f*side,1.81f-.29f*drop,-.99f);
            var dir=(center-muzzle+V.right*.245f*side).normalized;
            gun.rotation=Quaternion.FromToRotation(V.down,dir);
            gun.position=muzzle-dir*(.565f+hit*.045f);
            burst[i].gameObject.SetActive(hit>0);
            burst[i].SetPositionAndRotation(muzzle,Quaternion.LookRotation(dir)*Quaternion.Euler(0,0,71*f+31*i));
            burst[i].localScale=V.one*(f%4==0?.67f:.28f);
            Lit(flash[i],muzzle+dir*.21f,hit*2.45f,1,.45f,.08f);
        }
        var eye=at+new V(.042f*Sin(24*t),2.21f+.022f*hit+.4f*drop,-2.2f+.44f*drop);
        See(eye,center-V.up*.066f,70+7*drop+hit*1.5f,4*Sin(15*t)-8*drop);
    }
    void Row(float t){
        var ar=new[]{sister,murat,ia};
        for(int i=0;i<3;i++){
            var a=ar[i];Show(a,new V(10.46f+2.12f*i,-.11f,-8.82f),-90,t+i*.41f);
            a.Turn(B.Head,-3,3*Sin(t*5+i),5*Sin(i+t*4));
        }
        Bite(murat,.59f+.18f*Sin(t*12));Worm(sister,t,1);
        float slide=(f-23)/15f;
        float x=12.92f-2.12f*slide+.57f*E(58,69);
        foreach(var a in ar)if(a.root.position.x<x+1.58f)a.root.gameObject.SetActive(false);
        if(!murat.root.gameObject.activeSelf)jaw.gameObject.SetActive(false);
        if(!sister.root.gameObject.activeSelf)bug.gameObject.SetActive(false);
        var eye=new V(x,2.12f-.035f*slide,-8.82f);
        See(eye,eye+V.right*3+V.up*.18f+V.back*2.5f*E(64,69),72+8*Sin(PI*slide),3*Sin(t*6));
    }
    void Visitor(Actor a,float t,float start,float end){
        float e=t-start;
        float step=Ease(0,.65f,e);
        Show(a,mark+V.right*(1-step)*1.77f,270-90*Ease(.34f,.91f,e),t*.68f,1-Ease(.33f,.9f,e),e*1.46f);
        float plead=Beat(e,2.8f,3.7f,5.5f,6.94f);
        float h=Sin(t*6);
        a.Turn(B.Spine,4+5*plead+1.5f*h,6*Sin(t*3),4*h);
        a.Turn(B.Head,-8-6*plead+4*h,(a==sister?-21:12)*Sin(e*1.54f),5*h+6*Sin(t*2));
        float lift=Beat(e,.63f,1.44f,3.04f,3.88f);
        if(a==sister){
            Worm(a,t, Ease(.67f,1.32f,e));
            Hand(a,false,a.Head+new V(.254f,-.196f+.031f*h,-.18f),new V(-.38f,1,0),V.forward,V.left,.37f,true,lift);
            foreach(bool right in new[]{true,false}){
                float s=right?-1:1;
                Hand(a,right,a.Head+new V(s*.29f,-.37f+.09f*h,-.46f),new V(.19f*s,.62f,-1),V.right*s,V.up,.17f,false,plead);
            }
        }else{
            float open=Beat(e,1.24f,1.54f,2.61f,3.39f)+.91f*Beat(e,4.85f,5.44f,7.87f,9.41f);
            Bite(a,open*(.94f+.06f*h));
            foreach(bool right in new[]{true,false}){
                float s=right?-1:1;
                Hand(a,right,a.Head+new V(.178f*s,-.325f+.097f*Ease(2.66f,3.54f,e),-.197f),new V(-s*.59f,.94f,0),V.forward,V.right*(-s),.24f,false,Beat(e,2.07f,2.79f,4.2f,5.1f));
            }
        }
        if(e<1.34f)Crew(t);
        var enter=Ease(0,1.2f,e);var vote=Ease(end-.48f,end+.36f,t);
        var aim=V.Lerp(new V(1.82f,1.82f,-9.48f),a.Head-V.up*(.18f+.1f*Sin(2*e)),Ease(.28f,1.26f,e));
        float zoom=Beat(e,1,1.91f,2.55f,3.75f)+Beat(e,4.41f,5.46f,6.2f,7.8f);
        aim+=V.up*.079f*zoom;
        var eye=V.Lerp(new V(1.82f,2.63f,-14.94f),new V(1.81f+.51f*Sin(1.47f*e),2.16f+.132f*Sin(e*2),-11.77f+.28f*zoom),enter);
        eye=V.Lerp(eye,new V(1.83f+.14f*h,2.17f,-12.04f-.24f*Sin(t*2)),vote);
        aim=V.Lerp(aim,new V(1.82f,1.76f,-9.55f),vote);
        See(eye,aim,Lerp(Lerp(74,38-18*zoom,enter),54+2*h,vote),4*Sin(e*2.7f)*(1-vote));
    }
    void Shot(float t){
        f=RoundToInt(t*30);
        foreach(var a in cast)a.root.gameObject.SetActive(false);
        foreach(var o in guns)o.SetActive(false);foreach(var o in burst)o.gameObject.SetActive(false);foreach(var l in flash)l.enabled=false;
        jaw.gameObject.SetActive(false);bug.gameObject.SetActive(false);red.position=redBase;
        chair.SetActive(true);partnerChair.SetActive(true);
        Lit(key,new V(1.42f,2.63f,-10.7f),.34f,1,.82f,.69f);
        glow.enabled=gateLight.enabled=false;
        if(f<23){Fire(t);return;}
        if(f<69){Row(t);return;}
        if(f<117){
            Crew(t,true);
            var u=E(72,95);
            See(V.Lerp(new V(1.84f,2.25f,-8.84f),new V(.71f,2.03f,-11.09f),u),V.Lerp(V.Lerp(g.Head,partner.Head,.53f),g.Head-V.up*.107f,u),61-19*u-6*E(94,117),-5+8*u);
        }else if(f<389)Visitor(sister,t,3.9f,10.9f);
        else if(f<679)Visitor(murat,t,12.96667f,20.5f);
        else if(f<910){
            Crew(t);g.root.gameObject.SetActive(false);
            var u=E(678,738);var v=E(820,848);
            Worm(partner,t,E(701,734));Bite(partner,E(785,801)*(.91f+.09f*Sin(14*t)));
            var eye=V.Lerp(new V(1.04f,2.08f,-11.58f),new V(1.22f,2.23f,-11.51f),u);
            var aim=V.Lerp(mark+V.up*2,partner.Head-V.up*.136f,E(680,708));
            See(V.Lerp(eye,new V(1.14f,2.21f,-10.86f),v),aim-V.up*.18f*v,Lerp(69-40*u+3*Sin(t*4),48,v),5*Sin(t*3));
        }else if(f<996){Visitor(sister,5.28f+(t-30.33f)*.77f,3.9f,11);}
        else if(f<1119){Visitor(murat,17.8f+(t-33.2f)*.57f,12.96f,22);}
        else if(f<1204){Crew(t,true);Frame(g.Head-V.up*.15f,new V(.41f-.56f*E(1118,1204),.17f,1.42f-.55f*E(1119,1204)),51,-4+7*E(1119,1204));}
        else if(f<1300){
            Crew(t);var u=E(1203,1299);
            Frame(new V(1.49f+.68f*u,1.422f,-10.87f),new V(.04f,.63f,-.38f),54+12*Sin(PI*u),7-12*u);
        }else{
            Crew(t);g.root.gameObject.SetActive(false);var u=E(1298,1392);
            Frame(partner.Head-V.up*(.2f-.15f*u),new V(-1.67f+.9f*u,.34f-.27f*u,.67f),47-13*u,4-9*u);
            Worm(partner,t,.89f);Bite(partner,(1-E(1310,1357))*.8f);
        }
    }

    static MainSceneLifetimeScope Scope(){
        if(!Application.isPlaying || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!="Main")
            throw new InvalidOperationException("Start a dedicated Main Play Mode session first.");
        return Object.FindAnyObjectByType<MainSceneLifetimeScope>();
    }
    public static string PrepareSnow(){
        var scope=Scope();
        if(!QuickPlaySession.IsActive)throw new InvalidOperationException("Use a dedicated offline Quick Play session.");
        var service=scope.Container.Resolve<IEnvironmentService>();
        var model=scope.Container.Resolve<IEnvironmentModel>();
        var morning=Asset<EnvironmentPreset>("_Data/Environments/Snowy - Day.asset");
        service.SetPresetLocked(false);
        service.ApplyPreset(morning);
        service.SetRainEnabled(false);
        service.ForceSuspectProgress(0,1);
        service.SetPresetLocked(true);
        return model.CurrentPreset.CurrentValue.name+" dusk "+model.DayNightProgress.CurrentValue;
    }
    public static string Render(int width,int first,int last,int step,string folder){
        var model=Scope().Container.Resolve<IEnvironmentModel>();
        var preset=model.CurrentPreset.CurrentValue;
        if(!QuickPlaySession.IsActive||!Scope().Container.Resolve<IEnvironmentService>().IsPresetLocked||
            !preset||preset.name!="Snowy - Day"||preset.airborneWeather!=AirborneWeather.Snow)
            throw new InvalidOperationException("Use PrepareSnow in a dedicated offline Quick Play session first.");
        // A second camera in a bunker can have a local fog override. Refresh the
        // active outdoor preset through the runtime adapter for the checkpoint lens.
        Scope().Container.Resolve<IEnvironmentService>().ApplyPreset(model.CurrentPreset.CurrentValue);
        if(RenderSettings.skybox!=preset.Skybox)
            throw new InvalidOperationException("The active sky does not match the selected environment.");
        var take=new CheckpointTake();
        return take.Run(width,first,last,step,folder);
    }
    string Run(int width,int first,int last,int step,string folder){
        var xray=GameObject.Find("X ray machine");
        var weather=Object.FindAnyObjectByType<CheckpointWeather>();
        var emitter=new SerializedObject(weather).FindProperty("snow").objectReferenceValue as ParticleSystem;
        var hide=Object.FindObjectsByType<Renderer>().Where(r=>!r.forceRenderingOff &&
            (r.GetComponentInParent<InkStamp>()!=null || r.name=="Stamp"&&r.transform.parent!=null&&r.transform.parent.name.StartsWith("Stamp_") || r.name=="CrackOverlay" || (emitter&&r.gameObject==emitter.gameObject) || r.transform.parent?.name=="Inspection bay - works through day 6" ||
            r.transform.parent?.name=="Line035" && r.name=="Light" ||
            xray && r.transform.IsChildOf(xray.transform)||r.name.StartsWith("RollingShutter") && V.Distance(r.bounds.center,mark)<4)).ToArray();
        var asyncShaders=ShaderUtil.allowAsyncCompilation;
        var labels=Object.FindObjectsByType<Canvas>().Where(c=>c.name=="InkLabel"&&c.enabled).ToArray();
        // Keep the original window but tame the reflection of the extra film lights.
        var glass=Object.FindObjectsByType<Renderer>().First(r=>r.name=="Normal Glass" && r.transform.parent?.name=="Breakable Glass");
        var previousGlass=new MaterialPropertyBlock();glass.GetPropertyBlock(previousGlass);
        var boothGlass=new MaterialPropertyBlock();glass.GetPropertyBlock(boothGlass);
        boothGlass.SetColor("_BaseColor",new Color(.177f,.204f,.24f,.095f));
        boothGlass.SetColor("_SpecularColor",new Color(.0042f,.0035f,.0018f,1));
        // The game glass writes depth before its particle pass. Draw our copy last
        // so the actual flurries behind the window survive the depth test.
        var originalPane=glass.sharedMaterial;
        var deskLamp=Object.FindObjectsByType<Light>().FirstOrDefault(l=>l.type==LightType.Point&&
            V.Distance(l.transform.position,new V(2.80f,1.88f,-10.86f))<.08f);
        float deskIntensity=deskLamp?deskLamp.intensity:0;
        var pane=new Material(originalPane){renderQueue=3160};
        pane.SetFloat("_ZWrite",0);
        garbage.Add(pane);
        var prev=RenderTexture.active;
        try{
            glass.sharedMaterial=pane;
            glass.SetPropertyBlock(boothGlass);
            foreach(var r in hide)r.forceRenderingOff=true;
            foreach(var c in labels)c.enabled=false;
            Setup(width);White();

            // Reduce the runtime flurries on the capture copy to keep the faces clear.
            var flakes=Object.Instantiate(emitter,stage.transform);
            var billboards=flakes.GetComponent<ParticleSystemRenderer>();
            billboards.forceRenderingOff=false;
            billboards.maxParticleSize=.009f;
            flakes.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            const float snowfall=.68f;
            var main=flakes.main;
            var emission=flakes.emission;
            main.maxParticles=CeilToInt(main.maxParticles*snowfall);
            main.startSizeMultiplier*=Sqrt(snowfall);
            emission.rateOverTimeMultiplier*=snowfall;
            flakes.useAutoRandomSeed=false;flakes.randomSeed=1704;
            var copy=new ParticleSystem.Particle[main.maxParticles];
            var visible=new ParticleSystem.Particle[main.maxParticles];
            int lastSite=-1;
            Directory.CreateDirectory(folder);
            for(int i=first;i<=last;i+=step){
                Shot(i/30f);
                counterBounce.intensity=.22f;
                if(deskLamp)deskLamp.intensity=deskIntensity*.49f;
                // Recenter only on cuts so the snow stays fixed in world space during a dolly.
                int site=f>=23&&f<69?1:0;
                if(site!=lastSite){
                    var center=site==1?new V(9.5f,0,-8.82f):site==2?home:mark;
                    flakes.transform.position=new V(center.x,emitter.transform.position.y,center.z);
                    flakes.Simulate(9+f/30f,true,true,true);
                    lastSite=site;
                }else flakes.Simulate(step/30f,true,false,true);
                // Fade near-lens flakes and protect the center of the close-ups.
                int count=flakes.GetParticles(copy);
                var view=cam.transform.worldToLocalMatrix;
                for(int j=0;j<count;j++){
                    visible[j]=copy[j];
                    var loc=view.MultiplyPoint3x4(copy[j].position);
                    float fade=Ease(.58f,1.47f,loc.z);
                    if(loc.z<2.45f)fade*=Lerp(.19f,1,Ease(.12f,.54f,Abs(loc.x)));
                    var tint=copy[j].startColor;
                    tint.a=(byte)(tint.a*fade);
                    visible[j].startColor=tint;
                }
                flakes.SetParticles(visible,count);
                foreach(var pair in skins)if(pair.Key.gameObject.activeInHierarchy){
                    pair.Key.BakeMesh(pair.Value);
                    pair.Value.RecalculateBounds();
                }
                Conform();cam.Render();RenderTexture.active=rt;
                flakes.SetParticles(copy,count);
                read.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);
                File.WriteAllBytes(Path.Combine(folder,i.ToString("D4")+".jpg"),read.EncodeToJPG(96));
            }
            return $"{first}-{last} | {Scope().Container.Resolve<IEnvironmentModel>().CurrentPreset.CurrentValue.name} | {RenderSettings.skybox?.name}";
        }catch(Exception e){return e.ToString();}
        finally{
            foreach(var kv in old)if(kv.Key)kv.Key.sharedMaterials=kv.Value;
            if(deskLamp)deskLamp.intensity=deskIntensity;
            glass.sharedMaterial=originalPane;
            glass.SetPropertyBlock(previousGlass.isEmpty?null:previousGlass);
            foreach(var r in hide)r.forceRenderingOff=false;
            foreach(var c in labels)c.enabled=true;
            ShaderUtil.allowAsyncCompilation=asyncShaders;
            RenderTexture.active=prev;
            foreach(var a in cast)if(a!=null&&a.graph.IsValid())a.graph.Destroy();
            if(stage)Object.DestroyImmediate(stage);
            if(rt)Object.DestroyImmediate(rt);
            if(read)Object.DestroyImmediate(read);
            foreach(var obj in garbage)Object.DestroyImmediate(obj);
        }
    }
}
