using System;
using System.Linq;
using System.Collections;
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
    Actor g,partner,nini,sandro;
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
            var oldShoulder=a.localRotation;var oldElbow=e.localRotation;
            var goal=V.Lerp(h.position,target,weight);
            float x=V.Distance(a.position,e.position),y=V.Distance(e.position,h.position);
            var d=(goal-a.position).normalized;
            float len=Clamp(V.Distance(a.position,goal),Abs(x-y)+.001f,x+y-.002f);
            var pole=V.ProjectOnPlane(root.TransformDirection(right?.67f:-.67f,-1,-.35f),d).normalized;
            float along=(x*x-y*y+len*len)/(2*len);
            var elbow=a.position+d*along+pole*Sqrt(Max(0,x*x-along*along));
            a.rotation=Quaternion.FromToRotation(e.position-a.position,elbow-a.position)*a.rotation;
            e.rotation=Quaternion.FromToRotation(h.position-e.position,goal-e.position)*e.rotation;
            var settle=Ease(0,.35f,weight);
            a.localRotation=Quaternion.Slerp(oldShoulder,a.localRotation,settle);
            e.localRotation=Quaternion.Slerp(oldElbow,e.localRotation,settle);
        }
    }
    readonly Dictionary<SkinnedMeshRenderer,Mesh> skins=new();
    void Setup(int width){
        stage=new GameObject("Best friend • temporary shoot"){hideFlags=HideFlags.HideAndDontSave};
        stage.SetActive(false);
        cam=Node("Lens").AddComponent<Camera>();
        var source=Camera.main;
        cam.CopyFrom(source);cam.enabled=false;cam.nearClipPlane=.065f;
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
        cast.Add(nini=Citizen("Nini",idle));
        cast.Add(sandro=Citizen("Sandro",idle));

        Gear();
        glow=Node("Edge").AddComponent<Light>();glow.range=3.4f;
        var location=new V(0,0,0);
        home=location;
        if(Physics.Raycast(location+V.up*6,V.down,out var ground,10f))home.y=ground.point.y;
        var warm=Node("Desk practical").AddComponent<Light>();
        warm.transform.position=new V(1.9f,3.08f,-12.37f);warm.range=3.3f;warm.color=new Color(1,.71f,.43f);warm.intensity=1.66f;
        var rim=Node("Amber interior").AddComponent<Light>();
        rim.transform.position=new V(.68f,2.5f,-13.62f);rim.range=3.35f;rim.color=new Color(1,.57f,.28f);rim.intensity=1.84f;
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
        // The hair shares the jacket atlas. Grade only the capture copy of the hair.
        var hair=nini.root.Find("Sphere/Surface").GetComponent<MeshRenderer>();
        var ashBlonde=new Material(hair.sharedMaterial);garbage.Add(ashBlonde);
        ashBlonde.SetColor("_BaseColor",new Color(.87f,.864f,.855f,1));
        hair.sharedMaterial=ashBlonde;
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
    float f;
    // Native 60 fps on the master. The guide read runs at 16/15 original speed.
    const float Sample=16f/900f;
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
    static void Fingers(Actor a,bool right,V dir,V inward,float curl,bool index=false,float weight=1f,float spread=.061f){
        var start=right?B.RightIndexProximal:B.LeftIndexProximal;
        dir.Normalize();
        inward=V.ProjectOnPlane(inward,dir).normalized;
        for(int i=0;i<4;i++){
            var joint=a.Bone(start+i*3);
            var mid=a.Bone(start+i*3+1);
            var tip=a.Bone(start+i*3+2);
            if(!joint||!mid||!tip)continue;
            var forward=(dir+V.Cross(inward,dir)*((right?1:-1)*(1.5f-i)*spread)).normalized;
            var j0=joint.localRotation;var j1=mid.localRotation;var j2=tip.localRotation;
            float bend=i==0&&index?0:curl*(.94f+i*.031f);
            var aim=V.Slerp(forward,inward,bend);
            var axis=V.Cross(forward,inward).normalized;
            joint.rotation=Quaternion.FromToRotation(mid.position-joint.position,aim)*joint.rotation;
            mid.rotation=Quaternion.FromToRotation(tip.position-mid.position,Quaternion.AngleAxis(177*bend,axis)*forward)*mid.rotation;
            tip.rotation=Quaternion.AngleAxis(38*bend,axis)*tip.rotation;
            joint.localRotation=Quaternion.Slerp(j0,joint.localRotation,weight);
            mid.localRotation=Quaternion.Slerp(j1,mid.localRotation,weight);
            tip.localRotation=Quaternion.Slerp(j2,tip.localRotation,weight);
        }
    }
    static void Hand(Actor a,bool right,V target,V dir,V across,V inward,float curl,bool index=false,float w=1,float spread=.061f){
        if(w<=.001f)return;
        a.Reach(right,target,w);
        var h=a.Bone(right?B.RightHand:B.LeftHand);
        var from=h.rotation;
        Direct(a,right,dir,across);
        h.rotation=Quaternion.Slerp(from,h.rotation,w);
        Fingers(a,right,dir,inward,curl,index,w,spread);
    }
    readonly Dictionary<Renderer,Material[]> old=new();
    readonly Dictionary<Actor,Quaternion> basis=new();
    Transform red;V redBase;
    Transform jaw;
    void White(){
        var sh=ShaderUtil.CreateShaderAsset(File.ReadAllText("Tools/Unity/BestFriend/Pass3/Porcelain.shader"));
        garbage.Add(sh);
        var library=new Dictionary<Material,Material>();
        foreach(var r in Object.FindObjectsByType<MeshRenderer>()){
            if(!r.enabled||r.forceRenderingOff||r.transform.IsChildOf(stage.transform)||r.GetComponentInParent<InkStamp>()||r.name=="Normal Glass"||r.GetComponentInParent<SuspectCharacter>()||r.GetComponentInParent<KillMachineController>())continue;
            var original=r.sharedMaterials;var list=r.sharedMaterials;bool changed=false;
            for(int i=0;i<list.Length;i++){
                var m=list[i];if(!m||m.renderQueue>2500||m.shader.name.Contains("Fog")||m.shader.name.Contains("Skybox"))continue;
                if(!library.TryGetValue(m,out var copy)){
                    copy=new Material(sh);garbage.Add(copy);library[m]=copy;
                    var id=m.HasProperty("_BaseMap")?"_BaseMap":m.HasProperty("_MainTex")?"_MainTex":null;
                    if(id!=null&&m.GetTexture(id) is Texture2D tex){
                        copy.SetTexture("_Paper",tex);copy.SetTextureScale("_Paper",m.GetTextureScale(id));copy.SetTextureOffset("_Paper",m.GetTextureOffset(id));
                    }
                    copy.SetFloat("_Shade",m.name.ToLower().Contains("metal_fence")?.36f:m.name=="floor and rims"?.52f:m.name=="main walls"?.85f:1);
                }
                list[i]=copy;changed=true;
            }
            if(changed){old[r]=original;r.sharedMaterials=list;}
        }
        // Soft distant falloff starts behind the actual chainlink. A depth-writing
        // layer keeps the fog pass off the actors even through transparent wires.
        var far=new Material(sh);garbage.Add(far);far.SetFloat("_Shade",-1);
        var haze=Node("Distant grey");
        haze.transform.position=new V(1.8f,2,-4.19f);
        haze.transform.localScale=new V(42,22,1);
        haze.AddComponent<MeshFilter>().sharedMesh=Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        var hazeRender=haze.AddComponent<MeshRenderer>();
        hazeRender.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
        hazeRender.sharedMaterial=far;
        cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=new Color(.269f,.278f,.286f);
    }
    void Gear(){
        var shader=ShaderUtil.CreateShaderAsset(File.ReadAllText("Tools/Unity/BestFriend/Pass3/Tissue.shader"));
        garbage.Add(shader);tissue=new Material(shader);garbage.Add(tissue);
        jaw=Node("Split surfaces").transform;
        palate=new Mesh{name="Palate, gums and teeth"};garbage.Add(palate);
        jaw.gameObject.AddComponent<MeshFilter>().sharedMesh=palate;
        jaw.gameObject.AddComponent<MeshRenderer>().sharedMaterial=tissue;
    }
    Quaternion Axis(Actor a)=>a.Bone(B.Head).rotation*basis[a];
    // Each character keeps their original skin, eyes and UV islands. Split just
    // two paths along the baked topology. A second path down the symphysis lets
    // the two halves part independently while the hinge and neck stay welded.
    class Mandible
    {
        public MeshFilter surface;
        public Mesh original,opened;
        public int[] lip,chin;
        public int[] from,region,index;
        public int mid;
        public bool friend;
        public Mandible(bool buddy,SkinnedMeshRenderer source,Mesh skin){
            friend=buddy;
            surface=source.transform.Find("Surface").GetComponent<MeshFilter>();
            original=skin;opened=new Mesh{name="Moving mandible"};
            lip=buddy?new[]{169,177,187,367,369,366,342,341,336}:new[]{256,171,170,168,165,164,159,155};
            chin=buddy?new[]{369,365,362,361,360,359,356,351,346,182}:new[]{165,166,286,152,153,110,111};
            mid=Array.IndexOf(lip,chin[0]);
            var verts=skin.vertices;var uv=skin.uv;var tris=skin.triangles;
            // The six UV cuts on Sandro's lips have coincident positions. Walk
            // the welded one-ring to choose a side, but copy the unmerged UVs.
            var rep=Enumerable.Range(0,verts.Length).ToArray();
            for(int i=0;i<verts.Length;i++)
                for(int j=0;j<i;j++)
                    if((verts[i]-verts[j]).sqrMagnitude<.00015f*.00015f){rep[i]=rep[j];break;}
            foreach(int node in lip.Concat(chin))
                for(int k=0;k<verts.Length;k++)
                    if((verts[k]-verts[node]).sqrMagnitude<.00015f*.00015f)rep[k]=node;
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
            opened.vertices=from.Select(i=>verts[i]).ToArray();
            opened.uv=from.Select(i=>uv[i]).ToArray();
            var uv2=skin.uv2;if(uv2.Length==uv.Length)opened.uv2=from.Select(i=>uv2[i]).ToArray();
            var colors=skin.colors;if(colors.Length==uv.Length)opened.colors=from.Select(i=>colors[i]).ToArray();
            opened.triangles=index;
        }
    }
    Mesh palate;
    Material tissue;
    readonly Dictionary<Actor,Mandible> cut=new();
    Actor biting;
    float gape;
    void Bite(Actor a,float amount){
        if(amount<=.001f)return;
        biting=a;gape=Clamp01(amount);
    }
    // The first encounter uses the exact playable face asset. Keep the second
    // inspector's distinct topology and bespoke reaction on the production rig.
    SkinnedMeshRenderer maleSkin;
    Mesh intactMale,splitMale;
    MeshRenderer maleSurface;
    Material[] normalLook,splitLook;
    void PoseSandro(){
        if(!sandro.root.gameObject.activeInHierarchy)return;
        if(!maleSkin){
            maleSkin=skins.Keys.Single(o=>o.transform.IsChildOf(sandro.root)&&o.name=="Cube.001"&&o.sharedMesh.vertexCount==644);
            intactMale=maleSkin.sharedMesh;
            splitMale=Asset<Mesh>("_Models/Split Jaw/Sandro Split Jaw.asset");
            maleSurface=maleSkin.transform.Find("Surface").GetComponent<MeshRenderer>();
            normalLook=maleSurface.sharedMaterials;
            splitLook=normalLook.Append(Asset<Material>("_Models/Split Jaw/Oral Tissue.mat")).ToArray();
        }
        bool split=biting==sandro;
        maleSkin.sharedMesh=split?splitMale:intactMale;
        maleSurface.sharedMaterials=split?splitLook:normalLook;
        if(split){
            maleSkin.SetBlendShapeWeight(0,100*gape);
            maleSkin.SetBlendShapeWeight(1,100*Sin(f*.22f)*gape);
        }
    }
    void OpenFace(){
        foreach(var c in cut.Values)c.surface.sharedMesh=c.original;
        if(biting!=partner)return;
        var a=biting;bool buddy=a==partner;
        if(!cut.TryGetValue(a,out var jawCut)){
            var pair=skins.Single(p=>p.Key.transform.IsChildOf(a.root)&&p.Key.name==(buddy?"Cube.004":"Cube.001")&&p.Value.vertexCount==(buddy?505:644));
            jawCut=new Mandible(buddy,pair.Key,pair.Value);
            cut[a]=jawCut;garbage.Add(jawCut.opened);
        }
        var m=jawCut;
        jaw.gameObject.SetActive(true);
        jaw.SetPositionAndRotation(a.Bone(B.Head).position,Axis(a));
        var matrix=jaw.worldToLocalMatrix*m.surface.transform.localToWorldMatrix;
        var inverse=matrix.inverse;
        var v=m.original.vertices;
        for(int k=0;k<v.Length;k++)v[k]=matrix.MultiplyPoint3x4(v[k]);
        var lips=m.lip;var chin=m.chin;
        float y0=v[lips[m.mid]].y;
        float breath=Sin(f*.22f),lag=Sin(f*.129f+.2f);
        V Place(int i,int region){
            var p=v[i];
            float x=p.x-v[lips[m.mid]].x,y=p.y,z=p.z,ax=Abs(x);
            float w=Ease(.073f,buddy?.143f:.15f,z)*(1-Ease(.069f,.119f,ax));
            if(region==4||w<1e-4f)return p;
            if(region==3||i==lips[0]||i==lips[lips.Length-1])
                return p+new V(.006f*Sign(x),.002f,-.003f)*gape;
            float depth=Clamp01((y0-y)/(buddy?.058f:.091f));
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
            float drop=(buddy?.077f:.087f)*(.49f+.51f*front)+.006f*side*breath;
            return p+new V(side*(jawWidth+.008f*(1-front))*stroke,-drop*stroke,(.006f+depth*.019f+side*.005f*breath)*stroke)*weight;
        }
        var points=new V[m.from.Length];
        for(int i=0;i<points.Length;i++)points[i]=inverse.MultiplyPoint3x4(Place(m.from[i],m.region[i]));
        m.opened.vertices=points;
        m.opened.RecalculateBounds();m.opened.RecalculateNormals();m.opened.RecalculateTangents();
        var normals=m.original.normals;var update=m.opened.normals;
        for(int i=0;i<points.Length;i++){
            var q=v[m.from[i]];
            float w=Ease(.07f,.13f,q.z)*(1-Ease(.012f,.06f,q.y))*(1-Ease(.073f,.115f,Abs(q.x)))*Ease(.003f,.45f,gape);
            update[i]=V.Slerp(normals[m.from[i]],update[i],w*.78f);
        }
        m.opened.normals=update;
        m.surface.sharedMesh=m.opened;
        // Walk the exact moving edge, including its return under the chin.
        var upper=lips.Select(i=>Place(i,0)).ToArray();
        var left=lips.Take(m.mid+1).Select(i=>Place(i,-1)).ToArray();
        var right=lips.Skip(m.mid).Select(i=>Place(i,1)).ToArray();
        var tearL=chin.Select(i=>Place(i,-1)).ToArray();
        var tearR=chin.Select(i=>Place(i,1)).ToArray();
        tearL[tearL.Length-1]=tearR[tearR.Length-1]=v[chin.Last()];
        Interior(upper,left,right,tearL,tearR,buddy);
    }
    void Interior(V[] upper,V[] left,V[] right,V[] tearL,V[] tearR,bool buddy){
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
        var center=new V(0,(buddy?.006f:-.005f)-.052f*gape,buddy?.113f:.123f);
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
            float along=v*(buddy?.265f:.295f);
            var a=Arc(tearL,along);
            var b=Arc(tearR,along);
            for(int i=0;i<=8;i++){
                float u=i/8f;
                float across=Sin(PI*u);
                var q=V.Lerp(a,b,u);
                q.z-=gape*(.005f*across+.002f);
                if(v<.32f)q.z+=gape*.006f*(1-v/.32f)*across;
                q.y+=gape*(.018f+.005f*Sin(11*u))*across*Pow(v,3);
                var ridge=Pow(.5f+.5f*Sin(v*16+2*u+.48f*Sin(f*.17f)),6);
                var col=Color.Lerp(new Color(.092f,.011f,.019f,.01f),new Color(.43f,.082f,.054f,.38f),
                    .45f*ridge+.6f*(1-across)+.28f*v);
                int n=Vertex(q,col);
                if(i>0&&j>0)Quad(n-10,n-9,n,n-1);
            }
        }
        // Recess the base of the tongue behind the two lower tooth rows.
        // It spans the central notch when the two halves pull away.
        if(gape>.16f){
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
        const int around=8;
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
            for(int k=0;k<=7;k++){
                float v=k/7f;
                V p=anchor+axis*v+side*(v*(1-v)*bend*3.6f)+V.forward*(v*(1-v)*.016f*gape);
                var color=Color.Lerp(root,enamel,Clamp01((v+.04f)*3.25f))*(dark?.55f:1);
                float rad=width*(.85f+.22f*Sin(PI*v))*(1-v*v*.98f);
                int s=points.Count;
                for(int j=0;j<around;j++){
                    float angle=j*PI*.25f+.079f*id+.23f*v;
                    var q=p+(side*Cos(angle)+curl*Sin(angle)*.87f)*rad*(1+.093f*Sin(j*9+id+k));
                    Vertex(q,color*(1+.089f*Sin(5*j+id)));
                }
                Band(s,k);
            }
        }
        float emerge=Ease(.075f,.66f,gape);
        void RowOfTeeth(V[] path,float[] steps,float[] lengths,float[] offsets,float dir,int seed,bool deep=false){
            if(emerge<=.001f)return;
            for(int i=0;i<steps.Length;i++){
                int id=seed+i;
                var p=Arc(path,steps[i]);
                float fat=.0039f+.002f*(1+Sin(8.19f*id))*.5f;
                float width=fat*emerge*(deep?.75f:1);
                float length=lengths[i]*.001f*gape*(buddy?.87f:1);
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
        if(gape>.16f){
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
        if(gape>.2f){
            for(int j=0;j<3;j++){
                var a=Arc(upper,new[]{.227f,.645f,.765f}[j]);
                var b=j==0?Arc(left,.71f):Arc(right,j==1?.27f:.73f);
                a.z-=.003f;b.z-=.003f;
                for(int k=0;k<=7;k++){
                    float v=k/7f;
                    var p=V.Lerp(a,b,v)+new V(.0055f*Sin(f*.14f+j*2),-.019f,.012f)*v*(1-v);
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
        palate.Clear();palate.SetVertices(points);palate.SetColors(colors);
        palate.SetTriangles(indices,0);palate.RecalculateNormals();palate.RecalculateBounds();
    }

    readonly Dictionary<Actor,MeshRenderer> faces=new();
    readonly MaterialPropertyBlock worm=new();
    readonly Vector4[] points=new Vector4[16],sides=new Vector4[16],bounds=new Vector4[2];
    void Worm(Actor a,float t,float amount){
        if(amount<.01f)return;
        if(!faces.TryGetValue(a,out var surface)){
            var r=skins.Keys.Single(o=>o.transform.IsChildOf(a.root)&&o.name==(a==partner?"Cube.004":"Cube"));
            surface=r.transform.Find("Surface").GetComponent<MeshRenderer>();
            var m=new Material(surface.sharedMaterial);
            garbage.Add(m);
            var face=m.mainTexture;
            m.shader=Asset<Shader>("_Shaders/Character Shader.shader");m.mainTexture=face;
            surface.sharedMaterial=m;
            faces[a]=surface;
        }
        // The same subdermal shading as the playable anomaly, constrained to
        // the face. Eight delayed samples form one ridge in the skinned material.
        bool buddy=a==partner;var q=Axis(a);var h=a.Bone(B.Head).position;
        float clock=t-(buddy?23.18f:14.45667f);
        for(int j=0;j<8;j++){
            var path=SubdermalWormAnomaly.CheekOffset(clock,j/7f);
            float y=(buddy?.075f:.056f)+path.y;
            float x=(buddy?-.058f:-.062f)+path.x;
            float z=(buddy?.149f:.114f)+.42f*(x+.06f);
            var p=h+q*new V(x,y,z);
            float shape=SubdermalWormAnomaly.SegmentScale(j,clock);
            points[j]=new Vector4(p.x,p.y,p.z,amount*shape);
            sides[j]=q*new V(-.39f,0,.92f);
        }
        bounds[0]=new Vector4(h.x,h.y,h.z,.19f);
        worm.SetVectorArray("_WormPoints",points);worm.SetVectorArray("_WormSides",sides);
        worm.SetVectorArray("_WormBounds",bounds);
        worm.SetVector("_WormParams",new Vector4(.0055f,.0079f,.091f,1));
        worm.SetVector("_WormTint",new Vector4(1.61f,.52f,.41f,.94f));
        worm.SetVector("_WormShade",new Vector4(1.02f,.50f,0,0));
        surface.SetPropertyBlock(worm);
    }

    void Crew(float t,bool intro=false){
        chair.SetActive(true);partnerChair.SetActive(true);
        chair.transform.position=chairBase+V.left*.78f;
        partnerChair.transform.position=chairBase+V.right*.78f;
        Show(g,new V(1.04f,.91f,-12.14f),0,t*.65f,0,0,true);
        Show(partner,new V(2.60f,.91f,-12.14f),-8,t*.68f+.42f,0,0,true);
        float turn=E(682,725),tremor=Sin(t*25)*P(773,795,799,817);
        float address=intro?P(68,81,95,112):0;
        float pointing=intro?P(65,82,99,116):0;
        float flinch=P(759,774,778,788),convulse=P(777,793,803,839);
        float doubt=P(932,975,998,1058),down=P(1056,1090,1115,1177),alarm=P(1176,1195,1220,1284);
        float finalLook=E(1296,1370);
        g.Turn(B.Spine,6+Sin(t*4)+3.7f*address,9*turn-3*pointing,1);
        g.Turn(B.RightShoulder,-4*pointing,8*pointing,2.5f*pointing);
        g.Turn(B.Head,-14+2.2f*Sin(t*5)-3*address+3*P(74,81,86,93),intro?21-22*E(81,100):49*turn,-5+3*address);
        partner.Turn(B.Spine,7+1.4f*Sin(t*3)+1.1f*tremor+3*flinch-3.5f*convulse+4*down-3*alarm+2*finalLook,-19*turn+3*doubt,1+Sin(t*3)+1.8f*down);
        partner.Turn(B.Head,-16+1.5f*Sin(t*3)+1.4f*tremor+5*flinch-3*convulse-3*doubt+6*down-3.8f*alarm-2*finalLook,
            -44*turn+4*finalLook+5*flinch-3*doubt+9*down-2*alarm,-3-4*turn+7*E(907,972)+4*doubt-3*alarm);
        foreach(bool right in new[]{true,false}){
            int k=right?1:-1;
            Hand(g,right,new V(1.04f+.158f*k,1.384f,-11.518f),V.forward,V.left*k,V.down,.21f);
            var rest=new V(2.6f+.191f*k-.23f*turn,1.42f,-11.4f-.04f*turn);
            if(!right && f>=679){
                float lower=E(681,721);
                rest=V.Lerp(rest,new V(2.04f,1.08f,-11.67f),lower);
                partner.Turn(B.LeftShoulder,18*lower,20*lower,17*lower);
            }
            Hand(partner,right,rest,V.forward,V.left*k,V.down,.16f);
        }
        // He tries to hide his jaw with the near hand. Let it fall before
        // “both” so nothing competes with the actual split.
        if(f>=679){
            float guard=P(703,738,756,792);
            float slip=P(751,764,767,789);
            var close=partner.Head+new V(-.240f-.042f*slip,-.226f+.11f*guard-.047f*slip,-.113f+.027f*slip);
            Hand(partner,false,close,new V(.10f,.32f-.095f*slip,1),new V(-.04f,.94f,-.38f),
                 new V(.89f,-.09f,-.45f),.248f+.086f*slip,false,guard,.012f);
        }
        if(intro){
            float accent=P(78,83,86,98);
            Hand(g,true,g.Head+new V(.273f-.031f*accent,-.22f+.02f*Sin(7*t)+.024f*accent,.267f+.047f*accent),
                new V(-.49f,.82f-.23f*accent,.92f),V.up,V.left,.884f,true,pointing);
        }
    }
    // A single head turn inside the booth. With a fixed roll and a monotonic
    // angle we can join the real-time kill to the reverse even at full speed.
    void Hook(float t){
        Crew(t,true);
        float swivel=E(47,64),settle=E(60,86);
        var retreat=Ease(-8,42,f);
        var origin=V.Lerp(new V(1.777f,2.539f,-11.57f),new V(1.66f,2.549f,-12.66f),retreat);
        var at=V.Lerp(new V(1.829f,2.344f,-9.63f),new V(1.72f,2.20f,-9.63f),retreat);
        var end=new V(1.20f,2.04f,-10.91f);
        var eye=V.Lerp(origin,end,E(42,67));
        var focus=g.Head-V.up*.132f;
        var initial=Quaternion.LookRotation(at-origin);
        var reverse=Quaternion.LookRotation(focus-end);
        var bearing=Quaternion.Slerp(initial,reverse,swivel)*V.forward;
        cam.transform.SetPositionAndRotation(eye,Quaternion.LookRotation(bearing,V.up));
        // Already pulling away from the first impact when the clip starts.
        cam.fieldOfView=34+30*E(-9,44)-21*settle-2.3f*E(84,116);
    }
    Transform hare,skull;
    readonly Transform[] ears=new Transform[2];
    // A hanging hare in profile. Rings run from the hind feet down to the ears.
    void BuildHare(){
        Transform Joint(Transform parent,string name,float x,float y,float z){
            var tr=Node(name).transform;tr.SetParent(parent,false);
            tr.localPosition=new V(x,y,z)*.001f;return tr;
        }
        hare=Joint(stage.transform,"Hocks",0,0,0);
        skull=Joint(hare,"Neck",-2,-279,0);
        Material Fur(string hex,float shine=.03f){
            var m=new Material(Shader.Find("Universal Render Pipeline/Lit"));garbage.Add(m);
            ColorUtility.TryParseHtmlString("#"+hex,out var color);
            m.SetColor("_BaseColor",color);m.SetFloat("_Smoothness",shine);return m;
        }
        var coat=Fur("68635D");var bib=Fur("B6ADA0");var tips=Fur("3E3530");
        var lining=Fur("794440");var eye=Fur("130F10",.8f);var glint=Fur("A39B8B");
        void Part(Transform parent,Material mat,params (float x,float y,float z,float rx,float rz)[] rings){
            var part=Joint(parent,"Fur",0,0,0);
            var mesh=new Mesh();garbage.Add(mesh);
            var verts=new List<V>();var tri=new List<int>();
            const int sides=12;
            foreach(var r in rings)for(int i=0;i<sides;i++){
                float angle=i*PI*2/sides;
                verts.Add(.001f*new V(r.x+r.rx*Cos(angle),r.y,r.z+r.rz*Sin(angle)));
            }
            for(int k=0;k<rings.Length-1;k++)for(int i=0;i<sides;i++){
                int a=k*sides+i,b=k*sides+(i+1)%sides;
                tri.AddRange(new[]{a,b,a+sides,b,b+sides,a+sides});
            }
            mesh.SetVertices(verts);mesh.SetTriangles(tri,0);mesh.RecalculateNormals();
            part.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
            part.gameObject.AddComponent<MeshRenderer>().sharedMaterial=mat;
        }
        // Narrow waist, broad haunches, and a pale belly.
        Part(hare,coat,(0,-76,0,0,0),(4,-96,0,39,34),(0,-132,0,64,56),(-3,-165,0,62,53),
            (-5,-211,0,48,43),(0,-244,0,51,44),(5,-269,0,42,38),(7,-296,0,0,0));
        Part(hare,bib,(40,-105,0,0,0),(48,-140,0,17,36),(40,-171,0,18,37),(31,-213,0,15,31),(38,-249,0,14,33),(12,-293,0,0,0));
        Part(hare,bib,(-32,-67,0,0,0),(-46,-88,0,23,21),(-50,-102,0,24,22),(-40,-126,0,0,0));
        Part(skull,coat,(10,27,0,0,0),(14,6,0,44,37),(17,-21,0,62,51),
             (27,-53,0,68,48),(22,-72,0,51,36),(0,-86,0,24,24),(0,-91,0,0,0));
        Part(skull,bib,(53,-19,0,0,0),(69,-33,0,26,30),(80,-48,0,25,29),(72,-63,0,21,22),(55,-72,0,0,0));
        Part(skull,tips,(101,-39,0,0,0),(104,-45,0,7,13),(103,-54,0,5,7),(98,-57,0,0,0));
        for(int j=0;j<2;j++){
            int s=2*j-1;
            Part(hare,coat,(3,86,s*16,0,0),(8,74,s*16,16,15),(0,20,s*14,14,13),(0,-38,s*15,13,12),
                 (13,-77,s*23,18,16),(4,-109,s*35,32,25),(-1,-139,s*38,39,26),(-6,-177,s*37,29,21),(-10,-202,s*25,0,0));
            Part(hare,bib,(3,91,s*16,0,0),(6,84,s*16,15,14),(9,69,s*16,17,16),(0,53,s*15,0,0));
            int dx=j*16;
            Part(hare,coat,(9,-201,33*s,0,0),(23,-236,35*s,23,18),(82+dx,-261,29*s,15,13),
                (99+dx,-291,s*29,12,11),(107+dx,-307,s*32,0,0));
            Part(hare,bib,(96+dx,-283,s*30,0,0),(102+dx,-294,s*30,12,12),(109+dx,-313,s*31,10,10),(111+dx,-318,s*32,0,0));
            Part(skull,tips,(40,-32,45*s,0,0),(40,-36,45*s,10,7),(39,-43,45*s,14,9),(38,-50,45*s,11,8),(38,-55,45*s,0,0));
            Part(skull,eye,(40,-34,49*s,0,0),(39,-39,49*s,10,7),(39,-43,49*s,12,8),(38,-49,49*s,9,6),(38,-53,49*s,0,0));
            Part(skull,glint,(42,-39,56*s,0,0),(42,-41,56*s,2,2),(42,-43,56*s,0,0));
            var ear=ears[j]=Joint(skull,"Ear",-15+j*24,-63,s*19);
            Part(ear,coat,(0,13,0,0,0),(0,-15,0,11,8),(-6,-66,0,21,9),(-6,-99,0,18,7),(-3,-126,0,9,4),(0,-134,0,0,0));
            Part(ear,lining,(0,-9,-7,0,0),(-5,-58,-8,13,3),(-5,-91,-7,12,3),(-3,-117,-5,0,0));
            Part(ear,tips,(-4,-109,0,0,0),(-4,-117,0,14,7),(0,-135,0,7,5),(4,-142,0,0,0));
        }
    }
    void Reveal(Actor a,float n){
        if(n<480||n>754)return;
        if(!hare)BuildHare();
        hare.gameObject.SetActive(true);
        float rise=Ease(508,589,n),lower=Ease(615,706,n);
        float settle=Ease(575,621,n);
        var grip=a.Head+new V(-.39f+.116f*rise-.083f*lower,-.85f+.944f*rise-.026f*settle-1.13f*lower,-.32f-.056f*rise);
        float sway=-14*Beat(n,515,553,556,588)+8*Beat(n,555,591,596,623)-3*Beat(n,599,627,636,664)-9*lower;
        Hand(a,true,grip+new V(-.080f,.001f,-.082f),new V(.9f,.01f,.48f),V.up,V.left,.67f,false,Beat(n,480,525,707,741),.007f);
        hare.SetPositionAndRotation(grip,Quaternion.Euler(-6,14,-3+sway));
        skull.localRotation=Quaternion.Euler(0,-12,-13+4*settle-.65f*sway);
        for(int j=0;j<2;j++)ears[j].localRotation=Quaternion.Euler(3*j,0,-17+j*26-6*settle+.46f*sway);
    }
    void Visitor(Actor a,float t,float start,float end){
        float e=t-start;
        bool woman=a==nini;
        float duration=woman?.68f:.63f;
        float step=Ease(-.13f,duration,e);
        float pivot=Ease(.25f,.79f,e);
        Show(a,mark+V.right*(1-step)*1.58f,270-90*pivot,t*.68f,1-Ease(.33f,.8f,e),e*1.46f);
        float stop=Beat(e,.29f,.61f,.68f,.93f);
        float plead=woman?Beat(e,2.71f,3.62f,4.93f,5.96f):0;
        float hidden=woman?0:Beat(e,2.22f,2.88f,4.13f,5.05f);
        float lift=Beat(e,.58f,1.27f,2.81f,3.42f);
        float h=Sin(3.74f*e),w=Ease(.30f,.81f,e);
        float urge=woman?Beat(e,5.18f,5.89f,6.73f,7.67f):0;
        float recoil=woman?0:Beat(e,.78f,1.02f,1.1f,1.5f)+Beat(e,4.69f,4.91f,4.96f,5.40f);
        float wide=woman?0:Beat(e,.75f,1.29f,2.25f,2.99f)+Beat(e,4.73f,5.48f,8.23f,9.6f);
        float deny=woman?0:Beat(e,2.93f,3.32f,3.92f,4.39f)*Sin(e*8.9f);
        float swallow=woman?0:Beat(e,6.16f,6.51f,6.59f,6.92f);
        float appeal=woman?0:Beat(e,7.03f,7.84f,8.76f,9.71f);
        float braced=woman?Beat(e,6.85f,7.67f,8.38f,9.55f):0;
        float gasp=Beat(e,.97f,1.26f,1.54f,1.96f)+Beat(e,4.74f,5.18f,5.45f,6.24f);
        a.Turn(B.Spine,3+3*stop+6*plead+4.8f*hidden+.73f*h-4*recoil+2.6f*appeal+2*braced,
               (woman?-4:3)*lift-4*stop+3*appeal,1.3f*h-1.8f*urge);
        a.Turn(B.Neck,1.4f*recoil+2*swallow-2*urge,3*deny,2.3f*recoil);
        a.Turn(B.Head,-5-6*plead+1.66f*h+4*hidden-(woman?0:5*gasp)+3*swallow+5*recoil-3*appeal,
               woman?17*lift-6*plead+11*urge-5*braced:-6*lift+9*hidden-3*wide+5*deny+3*appeal,
               (woman?4:-2.5f)*lift+1.48f*h-4.6f*recoil-3*urge+3*braced);
        if(woman){
            Worm(a,t,Ease(.52f,.97f,e));
            a.Turn(B.LeftShoulder,-4*(lift+urge),3*plead,-4*plead);
            a.Turn(B.RightShoulder,-3*plead,-4*plead,3*plead);
            // Follow the moving ridge, then show both palms to the inspector.
            Hand(a,false,a.Head+new V(.235f-.014f*lift,-.206f+.041f*Ease(1.21f,2.7f,e),-.19f),
                new V(-.52f,.91f,-.13f),V.forward,V.left,.42f,true,lift);
            foreach(bool right in new[]{true,false}){
                float s=right?-1:1;
                float reach=right?Beat(e,2.74f,3.32f,5.38f,6.64f):plead;
                float up=Beat(e,3.75f,4.32f,4.47f,4.99f);
                var palm=a.Head+new V(s*(.235f+.022f*h-.042f*up),-.376f+.044f*h+.02f*s+.063f*up,-.395f-.063f*up);
                Hand(a,right,palm,new V(.13f*s,.59f+.23f*up,-1),V.right*s,V.up,.134f+.069f*up,false,reach);
            }
            // Pull one hand back to her temple on "reaches her brain".
            Hand(a,false,a.Head+new V(.21f,-.127f+.033f*h,-.148f),
                new V(-.38f,1,.125f),V.forward,V.left,.235f,false,urge);
            Hand(a,true,a.Head+new V(-.214f,-.47f+.017f*h,-.319f),
                new V(.17f,.45f,-1),V.left,V.up,.21f,false,braced);
        }else{
            float n=t/Sample;
            float lean=Beat(n,488,580,630,700);
            float open=wide*(.926f+.065f*Sin(e*7))-.11f*swallow;
            a.Turn(B.Spine,3*lean,-4*lean,0);
            a.Turn(B.Head,4*lean,3*lean,-6*lean);
            a.Turn(B.RightShoulder,-9*lean,4*lean,-6*lean);
            Bite(a,open);
            foreach(bool right in new[]{true,false}){
                float s=right?-1:1;
                float conceal=Beat(e,2.16f+.14f*s,2.88f+.08f*s,4.12f+.083f*s,4.95f+.17f*s);
                a.Turn(right?B.RightShoulder:B.LeftShoulder,-3*conceal+3*recoil,3*s*conceal,-3.9f*s*appeal);
                var p=a.Head+new V((.20f+.01f*deny)*s,-.416f+.081f*Ease(2.42f,3.27f,e)+.018f*s,
                       -.247f-.027f*s-.014f*Sin(e*8.4f));
                Hand(a,right,p,new V(-s*.616f,.94f,.03f*s),V.forward,V.right*(-s),.289f+.056f*deny,false,conceal);
                // The carrying arm settles below the counter for the vote.
            }
        }
        if(!woman)Reveal(a,t/Sample);
        if(e<1.4f)Crew(t);
        // Straight push from the two chairs to the window. The lens then holds
        // a fixed horizon while each clue and the decision get a different size.
        float enter=Ease(-.072f,.997f,e),vote=Ease(end-(woman?.39f:.57f),end+.21f,t);
        float detail=woman?Beat(e,.78f,1.77f,2.80f,3.71f):Beat(e,.69f,1.57f,2.14f,3.23f);
        float again=woman?Beat(e,4.61f,5.77f,6.69f,7.21f):Beat(e,4.42f,5.82f,6.91f,7.65f);
        float tight=detail+again;
        float decision=Ease(end-.12f,end+2.2f,t);
        var eye=V.Lerp(new V(1.82f,2.56f,-14.89f),new V(1.82f,2.24f,-11.80f),enter);
        eye+=new V(woman?-.08f:.075f,.035f,.206f)*tight;
        eye=V.Lerp(eye,new V(1.82f,2.155f,-12.16f),vote);
        var center=V.Lerp(new V(1.82f,1.91f,-9.30f),a.Head-V.up*Lerp(.205f,woman?.067f:.104f,tight),w);
        center.x=Lerp(1.82f,center.x,.33f)+.016f*(woman?1:0)*detail;
        center.y=Lerp(1.88f,center.y,enter)+.058f*again*(woman?1:0);
        center=V.Lerp(center,new V(1.82f,1.91f,-9.55f),vote);
        float lens=Lerp(68,36-(woman?18.6f:16.45f)*detail-(woman?13.4f:16.1f)*again,enter);
        if(!woman){
            center+=new V(-.126f,-.067f,0)*again*(1-vote);
            lens+=10.2f*again;
        }
        See(eye,center,Lerp(lens,45.7f-2.55f*decision,vote));
        // The light rises from the corresponding stamp, following the three spoken choices.
        if(t>end-.2f){
            float q=t-end;
            float pass=Beat(q,-.11f,.06f,.23f,.51f),yellow=Beat(q,.62f,.80f,1.07f,1.48f);
            float redLight=Beat(q,1.49f,1.71f,1.92f,2.18f);
            float intensity=pass+yellow+redLight;
            if(intensity>.001f){
                var color=(pass*new V(.33f,1,.41f)+yellow*new V(1,.68f,.24f)+redLight*new V(1,.08f,.035f))/intensity;
                Lit(glow,new V(1.82f+.34f*(redLight-pass),1.7f,-10.18f),.30f*intensity*(woman?1:1-.91f*pass),color.x,color.y,color.z);
            }
        }
    }
    // Pose the baked head in its own axes, preserving Misha's skin UVs and the worm.
    void NarrowEyes(){
        float amount=E(1340,1382)+.19f*P(1371,1387,1390,1401);
        if(amount<=0 || !partner.root.gameObject.activeInHierarchy)return;
        var skin=skins.Single(p=>p.Key.transform.IsChildOf(partner.root)&&p.Key.name=="Cube.004");
        var m=skin.Value;
        var toHead=Matrix4x4.TRS(partner.Bone(B.Head).position,Axis(partner),V.one).inverse*
                   skin.Key.transform.Find("Surface").localToWorldMatrix;
        var back=toHead.inverse;
        var v=m.vertices;
        for(int i=0;i<v.Length;i++){
            var p=toHead.MultiplyPoint3x4(v[i]);
            float x=Abs(p.x+.001f);
            if(p.z<.132f||x<.012f||x>.096f||p.y<.079f||p.y>.156f)continue;
            float inner=1-Ease(.02f,.09f,x);
            float lid=Ease(.099f,.113f,p.y)*(1-Ease(.126f,.149f,p.y));
            float lower=Ease(.083f,.095f,p.y)*(1-Ease(.096f,.103f,p.y));
            float k=.43f*amount*(p.x>0?.94f:1f);
            p.y+=k*(lower*.0036f-lid*(.0047f+.0095f*inner));
            p.x-=k*Sign(p.x)*.003f*lid*inner;
            v[i]=back.MultiplyPoint3x4(p);
        }
        m.vertices=v;
    }
    void Friend(float t){
        Crew(t);g.root.gameObject.SetActive(false);
        float lean=E(683,734);
        float part=E(779,807)*(1-E(904,960));
        float choice=E(823,848);
        float verdict=E(910,973);
        float look=E(1295,1404);
        Worm(partner,t,E(701,738)*(1-.5f*E(930,992)));
        Bite(partner,part*(.944f+.056f*Sin(t*6)));
        var start=new V(1.00f,2.12f,-11.53f);
        var close=new V(1.19f,2.148f,-11.57f);
        var eye=V.Lerp(start,close,lean);
        eye=V.Lerp(eye,new V(1.08f,2.19f,-11.26f),choice);
        eye=V.Lerp(eye,new V(1.21f,2.08f,-11.57f),verdict);
        eye=V.Lerp(eye,new V(1.64f,2.01f,-11.74f),look);
        var focus=partner.Head-V.up*(.168f-.084f*lean+.058f*part+.21f*choice-.069f*verdict-.195f*look);
        var lens=Lerp(57,31,lean)-2.8f*E(729,776)+3.5f*part;
        lens=Lerp(lens,48,choice);
        lens=Lerp(lens,42-1.75f*E(970,1290),verdict);
        lens=Lerp(lens,33.0f,look);
        // A short reflection from the selected stamp in each verdict. The
        // same eye line and framing stay readable throughout the comparison.
        float pass=P(964,977,993,1021),isolate=P(1063,1077,1093,1122),kill=P(1177,1192,1223,1305);
        float strength=pass+isolate+kill;
        if(strength>.001f){
            var tint=(pass*new V(.27f,1,.35f)+isolate*new V(1,.68f,.18f)+kill*new V(1,.075f,.045f))/strength;
            Lit(glow,new V(2.31f,1.50f,-11.12f),.215f*strength,tint.x,tint.y,tint.z);
        }
        See(eye,focus,lens);
    }
    // The result inserts use output frame numbers, including the two thinking beats.
    void Outcome(int i){
        float t=i/60f;
        stage.transform.Find("Distant grey").position=new V(1.8f,2,-2.32f);
        f=30*t;
        foreach(var a in cast)a.root.gameObject.SetActive(false);
        if(hare)hare.gameObject.SetActive(false);
        jaw.gameObject.SetActive(false);biting=null;red.position=redBase;
        foreach(var face in faces.Values)face.SetPropertyBlock(null);
        chair.SetActive(false);partnerChair.SetActive(false);
        glow.enabled=gateLight.enabled=false;
        if(i>=2664){
            float push=(i-2664)/60f;
            Lit(key,new V(1.66f,2.12f,-11.18f),.058f,1,.94f,.88f);
            See(new V(1.84f,2.51f-.18f*push,-12.37f+.28f*push),new V(1.84f,1.34f,-10.875f),54-4*push);
            return;
        }
        int kind=i<2022?0:i<2257?1:2;
        int start=kind==0?1817:kind==1?2022:2257;
        float e=(i-start)/60f;
        if(i<start+39 || i>=2413){
            bool finish=i>=2413;
            float v=finish?Ease(2412,2484,i):Ease(-4,44,i-start);
            float x=1.54f+.30f*kind;
            var spot=new V(x,1.46f,-10.875f);
            var color=kind==0?new V(.24f,1,.32f):kind==1?new V(1,.62f,.08f):new V(1,.05f,.027f);
            Lit(glow,spot+new V(.05f,.17f,-.21f),(finish?.014f:.085f)*(1.35f-v*.46f),color.x,color.y,color.z);
            Lit(key,spot+new V(-.15f,.41f,-.32f),finish?.010f:.046f,1,.9f,.76f);
            var eye=spot+new V((kind-1)*(.144f-.123f*v),.53f-.15f*v,-.63f+.15f*v);
            if(finish){
                chair.SetActive(true);chair.transform.position=chairBase+new V(-.15f,0,.36f);
                Show(g,new V(1.67f,.96f,-11.78f),8,t*.7f,0,0,true);
                g.Turn(B.Spine,23,4,0);
                float reach=Ease(2415,2451,i);
                float close=Ease(2442,2468,i);
                float lift=Ease(2468,2494,i);
                red.position=redBase+V.up*(.039f*lift);
                var center=red.GetComponent<MeshRenderer>().bounds.center;
                var wrist=center+V.Lerp(new V(-.079f,.258f,-.4495f),new V(-.045f,.037f,-.139f),reach);
                var direction=V.Lerp(new V(.43f,-.44f,.88f),new V(.56f,-.07f,.83f),reach);
                Hand(g,true,wrist,direction,V.up,V.left,.16f+.59f*close,false,1,.054f-.044f*close);
                // Oppose the thumb against the near side of the handle before the fingers close.
                var thumb=g.Bone(B.RightThumbProximal);
                var knuckle=g.Bone(B.RightThumbIntermediate);
                var tip=g.Bone(B.RightThumbDistal);
                float oppose=Ease(2423,2444,i);
                thumb.rotation=Quaternion.Slerp(Quaternion.identity,
                    Quaternion.FromToRotation(knuckle.position-thumb.position,new V(-.62f,-.01f,.84f)),oppose)*thumb.rotation;
                knuckle.rotation=Quaternion.Slerp(Quaternion.identity,
                    Quaternion.FromToRotation(tip.position-knuckle.position,new V(-.20f+.25f*close,-.15f,1)),oppose)*knuckle.rotation;
                See(spot+new V(.78f-.11f*v,.40f-.10f*v,-.24f+.36f*v),spot+new V(-.015f,-.127f,-.023f),41-3*v);
            }else See(eye,spot-V.up*(.171f-.045f*v),42-3*v);
            return;
        }
        float u=Clamp01((e-.65f)/(kind==0?2.76f:kind==1?3.26f:1.95f));
        if(kind==0){
            // The civilians face the checkpoint. Misha is already inside, directly behind them.
            float notice=Ease(.12f,.54f,u),shock=Ease(.56f,.80f,u);
            Show(sandro,new V(1.37f,-.11f,-8.98f),164,t*.56f);
            Show(nini,new V(2.28f,-.11f,-8.92f),195,t*.54f);
            Show(partner,new V(1.82f,-.11f,-8.04f),180,t*.78f,1,t*.64f);
            sandro.Turn(B.Head,-4,-48*notice,4*notice);
            nini.Turn(B.Head,3,56*Ease(.28f,.7f,u),-5*shock);
            sandro.Turn(B.Spine,-12*shock,-17*notice,9*shock);
            nini.Turn(B.Spine,-7*shock,25*notice,-11*shock);
            partner.Turn(B.Spine,4+13*shock,0,0);
            partner.Turn(B.Head,4-13*shock,16*(1-notice),-8+11*shock);
            Bite(partner,Ease(.40f,.71f,u)*(.93f+.06f*Sin(t*7)));
            Worm(partner,t,.7f);
            Lit(key,new V(1.76f,3,-9.23f),.88f,1,.89f,.79f);
            var focus=partner.Head-V.up*(.70f-.50f*u);
            See(new V(1.83f,2.64f-.28f*u,-10.47f+1.09f*u),focus,73-33*u);
        }else if(kind==1){
            Show(partner,new V(1.8f,-.11f,-4.18f),180,t*.78f,1,t*.65f);
            partner.Turn(B.Head,-7+9*u,10-13*u,6*Sin(u*PI));
            float reach=Ease(.03f,.44f,u);
            Hand(partner,true,partner.Head+new V(-.192f,-.20f-.13f*u,-.52f),V.up,V.right,V.back,.22f,false,reach);
            Lit(key,new V(1.5f,2.87f,-5.31f),.52f,1,.94f,.78f);
            float reveal=Ease(-.06f,.31f,u);
            var eye=V.Lerp(new V(1.7f,3.78f,-7.95f),new V(1.68f,2.88f-.20f*u,-6.68f+.72f*u),reveal);
            var focus=V.Lerp(new V(1.8f,3.25f,-4.71f),partner.Head-V.up*(.54f-.20f*u),reveal);
            See(eye,focus,59-10*reveal-6*u);
        }else{
            Crew(t);
            Lit(key,new V(1.42f,2.63f,-10.7f),.37f,1,.85f,.73f);

            See(new V(3.09f-.36f*u,2.20f,-11.65f+.18f*u),g.Head-V.up*(.50f-.18f*u),48-10*u);
        }
    }

    Transform carriage;
    GameObject scannerRig;
    XRaySwivelController swivel;
    XRayCamera scanner;
    Camera feed;
    void ScanNini(float n){
        if(n<990||n>=1168){
            if(scannerRig)scannerRig.SetActive(false);
            return;
        }
        if(!carriage){
            var control=Object.FindAnyObjectByType<XRayJoystickController>(FindObjectsInactive.Include);
            var mount=(Transform)new SerializedObject(control).FindProperty("_monitorTransform").objectReferenceValue;
            var holder=Node("Operator view");
            holder.SetActive(false);
            scannerRig=holder;
            var machine=Object.Instantiate(mount.parent,holder.transform,true);
            carriage=machine.GetChild(mount.GetSiblingIndex());
            swivel=machine.GetComponentInChildren<XRaySwivelController>(true);
            foreach(var b in machine.GetComponentsInChildren<Behaviour>(true))
                if(!(b is XRayCamera||b is UniversalAdditionalCameraData||b==swivel))b.enabled=false;
            foreach(var r in machine.GetComponentsInChildren<Renderer>(true))
                r.forceRenderingOff=r.GetComponentInParent<XRayJoystickController>()!=null;
            foreach(var c in machine.GetComponentsInChildren<Collider>(true))c.enabled=false;
            carriage.localScale=mount.lossyScale;
            carriage.rotation=mount.rotation;
            foreach(var r in carriage.GetComponentsInChildren<Renderer>(true))r.forceRenderingOff=false;

            scanner=carriage.GetComponentInChildren<XRayCamera>(true);
            feed=scanner.GetComponent<Camera>();feed.enabled=false;
            var config=new SerializedObject(scanner);
            var anatomy=(XRayAnatomy)config.FindProperty("_anatomy").objectReferenceValue;
            var texture=new RenderTexture(1920,1500,24);garbage.Add(texture);
            config.FindProperty("_targetTexture").objectReferenceValue=texture;
            config.ApplyModifiedPropertiesWithoutUndo();
            holder.SetActive(true);
            scanner.SetMode(scanner.Modes.ToList().FindIndex(x=>x.Name=="Organs"));
            var panel=scanner.ScreenRenderer;
            var mat=new Material(panel.sharedMaterial);garbage.Add(mat);
            mat.SetFloat("_Brightness",.68f);mat.SetFloat("_GlowStrength",.12f);
            mat.SetTexture("_MainTex",texture);panel.sharedMaterial=mat;
            // Shot actors have only their Animator, no network suspect. Use the game's
            // exact rest-pose fit on this rig, then submit it to the normal URP pass.
            var type=typeof(XRayAnatomy).GetNestedType("Fit",System.Reflection.BindingFlags.NonPublic);
            var fit=Activator.CreateInstance(type,nini.anim,anatomy,DisplacedOrgansAnomaly.Layout.Healthy);
            void Supply(IReadOnlyList<XRayCamera.Target> list,string name){
                var targets=(List<XRayCamera.Target>)list;targets.Clear();
                if(name!=null)targets.AddRange((List<XRayCamera.Target>)type.GetField(name).GetValue(fit));
            }
            Supply(scanner.SkeletonTargets,"Bones");Supply(scanner.OrganTargets,"Organs");
            Supply(scanner.BodyTargets,null);Supply(scanner.ParasiteTargets,null);
            foreach(var r in nini.root.GetComponentsInChildren<MeshRenderer>().Where(r=>r.name=="Surface"))
                ((List<XRayCamera.Target>)scanner.BodyTargets).Add(new XRayCamera.Target{
                    Renderer=r,SubMeshCount=r.sharedMaterials.Length,Color=Color.white});
        }
        float slide=Beat(n,993,1055,1133,1167);
        float zoom=Beat(n,1040,1103,1126,1153);
        var panelCenter=scanner.ScreenRenderer.bounds.center;
        float wide=Beat(n,991,1028,1043,1088);
        cam.transform.position+=new V(.1f,-.075f,-.56f)*wide;
        var eye=cam.transform.position;
        var head=nini.Head;
        var focus=head+new V(.012f,-.015f+.058f*zoom,0);
        var window=V.Lerp(eye,focus,(-10.35f-eye.z)/(focus.z-eye.z));
        carriage.position+=window+new V(.27f,1.12f,0)*(1-slide)-panelCenter;
        var view=Beat(n,991,1030,1055,1100);
        cam.fieldOfView=Lerp(cam.fieldOfView,48,view);
        cam.fieldOfView=Lerp(Lerp(cam.fieldOfView,43,Beat(n,1129,1153,1154,1167)),19,zoom);
        cam.transform.rotation=Quaternion.Slerp(cam.transform.rotation,Quaternion.LookRotation(focus-eye),slide);
        swivel.SendMessage("LateUpdate");
        scanner.SetMode(n<1090?0:1);
        scanner.AlignToScreen(cam.transform);
        var targets=(List<XRayCamera.Target>)scanner.ParasiteTargets;
        targets.Clear();
        var axis=Axis(nini);var root=nini.Bone(B.Head).position;
        for(int j=0;j<24;j++){
            float u=j/23f;
            float t=Ease(1054,1125,n)-.46f*u;
            var initial=V.Lerp(points[j/3],points[Min(7,j/3+1)],(j%3)/3f);
            var path=new V(-.065f-.044f*Sin(PI*t)+.006f*Sin(12*t+.15f*n),.065f+.093f*t,.114f-.027f*t);
            var position=V.Lerp(initial,root+axis*path,Ease(0,.28f,t+.46f*u));
            float r=.013f*(1-.4f*u*u)*SubdermalWormAnomaly.SegmentScale(j/3,n*Sample);
            targets.Add(new XRayCamera.Target{Joint=stage.transform,Mesh=Resources.GetBuiltinResource<Mesh>("Sphere.fbx"),
                Local=Matrix4x4.TRS(position,Quaternion.identity,V.one*r),SubMeshCount=1,Color=new Color(1,.84f,.29f)});
        }
    }
    void Shot(float t){
        f=t*30;
        foreach(var a in cast)a.root.gameObject.SetActive(false);
        if(hare)hare.gameObject.SetActive(false);
        jaw.gameObject.SetActive(false);biting=null;red.position=redBase;
        foreach(var face in faces.Values)face.SetPropertyBlock(null);
        chair.SetActive(true);partnerChair.SetActive(true);
        Lit(key,new V(1.42f,2.63f,-10.7f),.37f,1,.85f,.73f);
        glow.enabled=gateLight.enabled=false;
        if(f<117)Hook(t);
        else if(f<407)Visitor(sandro,t,3.9f,11.43333f);
        else if(f<679)Visitor(nini,t,13.566667f,20.56667f);
        else Friend(t);
    }

    static MainSceneLifetimeScope Scope(){
        if(!Application.isPlaying || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!="Main")
            throw new InvalidOperationException("Start a dedicated Main Play Mode session first.");
        return Object.FindAnyObjectByType<MainSceneLifetimeScope>();
    }
    public static string PrepareSnow(){
        var scope=Scope();
        if(!IsSet())throw new InvalidOperationException("Use a dedicated offline Quick Play session.");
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
    public static string Master(int width,int first,int last,int step,string folder)=>Offline(width,first,last,step,folder,true);
    public static string Render(int width,int first,int last,int step,string folder)=>Offline(width,first,last,step,folder,false);
    public static string Outcomes(int width,int first,int last,string folder){
        if(first<1817||(last>2494 && (first<2664 || last>2723))||first>last)throw new ArgumentOutOfRangeException();
        return Offline(width,first,last,1,folder,true,true);
    }
    static string Offline(int width,int first,int last,int step,string folder,bool master,bool outcomes=false){
        var model=Scope().Container.Resolve<IEnvironmentModel>();
        var preset=model.CurrentPreset.CurrentValue;
        if(!IsSet()||!Scope().Container.Resolve<IEnvironmentService>().IsPresetLocked||
            !preset||preset.name!="Snowy - Day"||preset.airborneWeather!=AirborneWeather.Snow)
            throw new InvalidOperationException("Use PrepareSnow in a dedicated offline Quick Play session first.");
        // A second camera in a bunker can have a local fog override. Refresh the
        // active outdoor preset through the runtime adapter for the checkpoint lens.
        Scope().Container.Resolve<IEnvironmentService>().ApplyPreset(model.CurrentPreset.CurrentValue);
        if(RenderSettings.skybox!=preset.Skybox)
            throw new InvalidOperationException("The active sky does not match the selected environment.");
        var take=new CheckpointTake();
        var frames=take.Run(width,first,last,step,folder,false,master,outcomes);
        while(frames.MoveNext()){}
        return $"{first}-{last} | {preset.name} | {RenderSettings.skybox?.name}";
    }
    static bool IsSet()=>Application.isPlaying&&QuickPlaySession.IsActive&&
        SaveDataManager.Instance.ActiveSlotIndex==-1&&SuspectController.Instance.IsServer&&
        UnityEngine.SceneManagement.SceneManager.GetActiveScene().name=="Main"&&
        Unity.Netcode.NetworkManager.Singleton.ConnectedClientsIds.Count==1;
    public static string CallToWindow(){
        if(!IsSet()||SuspectController.Instance.HasEntityAtWindow||SuspectController.Instance.CurrentSuspect)
            return "Needs an empty offline Quick Play window, no save slot.";
        // Return only the machine to its start-of-shift state before a retake.
        var km=KillMachineController.Instance;
        var machine=new SerializedObject(km);
        var shield=(GameObject)machine.FindProperty("killShield").objectReferenceValue;
        var guns=(GameObject)machine.FindProperty("guns").objectReferenceValue;
        if(shield.activeInHierarchy)return "Machine still running";
        km.ResetBloodSplatter();
        if(guns.activeSelf)guns.SetActive(false);
        ShiftManager.Instance.OpenBoothShutter();
        var point=new GameObject("Booth mark");
        point.transform.SetPositionAndRotation(new V(1.78f,.066f,-12.97f),Quaternion.identity);
        GoodCopBadCop.Autopilot.AutopilotGame.Player.SetPosition(point.transform);
        Object.Destroy(point);
        SuspectController.ForceNextSuspectSkipEntryDialogue=true;
        SuspectController.ForceNextSuspectNoPaperwork=true;
        SuspectController.Instance.SpawnScriptedSuspect(Prefab("Characters/NPCs/Suspect_Chichiko").GetComponent<SuspectCharacter>());
        return "Wait until Chichiko is stationary at the booth.";
    }
    public static string Shoot(int width,string folder){
        var s=SuspectController.Instance.CurrentSuspect;
        if(!IsSet()||!s||s.name!="Suspect_Chichiko(Clone)"||V.Distance(s.transform.position,mark)>.7f||
           Time.captureFramerate!=0||Time.timeScale!=1||Scope().Container.Resolve<IEnvironmentModel>().CurrentPreset.CurrentValue.name!="Snowy - Day")
            return "Needs dedicated offline Quick Play, Chichiko at booth and snow.";
        var machine=KillMachineController.Instance;
        if(File.Exists(Path.Combine(folder,"live.txt")))return "Use an empty take folder.";
        var take=new CheckpointTake();
        machine.StartCoroutine(take.Run(width,0,219,1,folder,true,true));
        return "Recording active at "+folder;
    }
    IEnumerator Run(int width,int first,int last,int step,string folder,bool live,bool master,bool outcomes=false){
        var saveRate=Time.captureDeltaTime;
        var log=Path.Combine(folder,"live.txt");
        void Note(string value)=>File.AppendAllText(log,value+"\n");
        var machine=new SerializedObject(KillMachineController.Instance);
        var deployed=(GameObject)machine.FindProperty("guns").objectReferenceValue;
        var shield=(GameObject)machine.FindProperty("killShield").objectReferenceValue;
        var shots=(AudioSource)machine.FindProperty("shootSFX").objectReferenceValue;
        var suspect=SuspectController.Instance.CurrentSuspect;
        bool complete=false;
        var xray=GameObject.Find("X ray machine");
        var weather=Object.FindAnyObjectByType<CheckpointWeather>();
        var emitter=new SerializedObject(weather).FindProperty("snow").objectReferenceValue as ParticleSystem;
        var hide=Object.FindObjectsByType<Renderer>().Where(r=>!r.forceRenderingOff &&
            (r.transform.IsChildOf(PlayerInstance.Instance.transform)||r.GetComponentInParent<InkStamp>()!=null || r.name=="Stamp"&&r.transform.parent!=null&&r.transform.parent.name.StartsWith("Stamp_") || r.name=="CrackOverlay" || (emitter&&r.gameObject==emitter.gameObject) || r.transform.parent?.name=="Inspection bay - works through day 6" ||
            r.transform.parent?.name=="Line035" && r.name=="Light" ||
            xray && r.transform.IsChildOf(xray.transform)||r.name.StartsWith("RollingShutter") && V.Distance(r.bounds.center,mark)<4)).ToArray();
        var ash=Object.FindObjectsByType<MeshRenderer>().Where(r=>r.enabled&&!r.forceRenderingOff&&r.sharedMaterial&&r.sharedMaterial.shader.name.Contains("VolumetricFog")).ToArray();
        var mist=Object.FindObjectsByType<MeshRenderer>().Where(r=>r.enabled&&!r.forceRenderingOff&&r.sharedMaterial&&r.sharedMaterial.shader.name.StartsWith("VolumetricLights/")).ToArray();
        float previousFog=RenderSettings.fogDensity;
        var asyncShaders=ShaderUtil.allowAsyncCompilation;
        var labels=Object.FindObjectsByType<Canvas>().Where(c=>c.name=="InkLabel"&&c.enabled).ToArray();
        // Keep the original window but tame the reflection of the extra film lights.
        var glass=Object.FindObjectsByType<Renderer>().First(r=>r.name=="Normal Glass" && r.transform.parent?.name=="Breakable Glass");
        var previousGlass=new MaterialPropertyBlock();glass.GetPropertyBlock(previousGlass);
        var boothGlass=new MaterialPropertyBlock();glass.GetPropertyBlock(boothGlass);
        boothGlass.SetColor("_BaseColor",new Color(.126f,.149f,.183f,.023f));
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
            foreach(var r in ash)r.forceRenderingOff=true;
            Setup(width);White();
            RenderSettings.fogDensity=previousFog*.31f;
            foreach(var r in mist)if(r.name.Contains("Spot"))r.forceRenderingOff=true;

            // Reduce the runtime flurries on the capture copy to keep the faces clear.
            var flakes=Object.Instantiate(emitter,stage.transform);
            var billboards=flakes.GetComponent<ParticleSystemRenderer>();
            billboards.forceRenderingOff=false;
            billboards.maxParticleSize=.009f;
            flakes.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            const float snowfall=.40f;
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
            if(live){
                Note("Source = SuspectController.Kill | "+suspect+" | "+AssetDatabase.GetAssetPath(shots.clip));
                Time.captureDeltaTime=Sample;
                SuspectController.Instance.Kill();
                for(int n=0;n<370&&(n<335||!deployed.activeInHierarchy);n++){
                    yield return null;
                    if(n==334)Note(string.Join(" , ",deployed.GetComponentsInChildren<Transform>(true).Where(a=>a.name.StartsWith("WFX_")).Select(a=>a.position.ToString())));
                    if(n%6==0)Note($"wait {n} | shield {shield.activeInHierarchy} | {suspect.animator.GetCurrentAnimatorClipInfo(0).FirstOrDefault().clip?.name}");
                }
                if(!deployed.activeInHierarchy)throw new InvalidOperationException("No live guns at the window");
            }
            var positions=new System.Text.StringBuilder();
            for(int i=first;i<=last;i+=step){
                if(live){
                    if(i>0)yield return null;
                    // Sample the original game objects. No capture-only suppression of hit particles.
                    if(i==0||i==45||i==85||i==145||i==210){
                        var bursts=Object.FindObjectsByType<AutoDestroy>().Where(o=>o.transform.Find("Gut")).ToArray();
                        int active=bursts.Sum(o=>o.transform.Find("Gut").GetComponentsInChildren<ParticleSystem>(true)
                            .Count(p=>p.gameObject.activeInHierarchy || p.particleCount>0));
                        int spray=bursts.Sum(o=>o.GetComponentsInChildren<ParticleSystem>().Sum(p=>p.particleCount));
                        Note($"Hits {i} | bursts {bursts.Length} | active chunks {active} | spray particles {spray}");
                    }
                    if(i==18)Note(string.Join(" , ",deployed.GetComponentsInChildren<Transform>(true).Where(a=>a.name.StartsWith("WFX_")).Select(a=>a.position.ToString())));
                    Note($"{i} | {Time.frameCount} | shield {shield.activeInHierarchy} | guns {deployed.activeInHierarchy} | sound {shots.isPlaying} ({shots.time:F4}) | {suspect.animator.GetCurrentAnimatorClipInfo(0).FirstOrDefault().clip?.name} | {suspect.animator.GetBoneTransform(B.Head).position}");
                }
                if(outcomes)Outcome(i);else if(master)Shot(i*Sample);else Shot(i/30f);
                if(master&&!outcomes)ScanNini(i);
                if(master){
                    var p=cam.transform.position;var q=cam.transform.rotation;
                    positions.AppendLine(FormattableString.Invariant($"{i},{p.x:R},{p.y:R},{p.z:R},{q.x:R},{q.y:R},{q.z:R},{q.w:R},{cam.fieldOfView:R}"));
                }
                counterBounce.intensity=.25f;
                if(deskLamp)deskLamp.intensity=deskIntensity*.56f;
                // Recenter only on cuts so the snow stays fixed in world space during a dolly.
                int site=0;
                if(site!=lastSite){
                    var center=mark;
                    flakes.transform.position=new V(center.x,emitter.transform.position.y,center.z);
                    if(master){
                        flakes.Simulate(9,true,true,true);
                        for(int pre=0;pre<i;pre++)flakes.Simulate(Sample,true,false,false);
                    }else flakes.Simulate(9+f/30f,true,true,true);
                    lastSite=site;
                }else flakes.Simulate(step*(master?Sample:1f/30f),true,false,!master);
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
                PoseSandro();
                foreach(var pair in skins)if(pair.Key.gameObject.activeInHierarchy){
                    pair.Key.BakeMesh(pair.Value);
                    pair.Value.RecalculateBounds();
                }
                NarrowEyes();OpenFace();
                if(feed&&scannerRig.activeInHierarchy)feed.Render();
                cam.Render();RenderTexture.active=rt;
                flakes.SetParticles(copy,count);
                read.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);
                File.WriteAllBytes(Path.Combine(folder,i.ToString("D4")+".jpg"),read.EncodeToJPG(97));
                RenderTexture.active=prev;
            }
            if(master)File.WriteAllText(Path.Combine(folder,$"lens-{first:0000}.csv"),positions.ToString());
            complete=true;
        }
        finally{
            if(live)Time.captureDeltaTime=saveRate;
            foreach(var kv in old)if(kv.Key)kv.Key.sharedMaterials=kv.Value;
            if(deskLamp)deskLamp.intensity=deskIntensity;
            glass.sharedMaterial=originalPane;
            glass.SetPropertyBlock(previousGlass.isEmpty?null:previousGlass);
            foreach(var r in hide)r.forceRenderingOff=false;
            foreach(var r in ash)if(r)r.forceRenderingOff=false;
            foreach(var c in labels)c.enabled=true;
            RenderSettings.fogDensity=previousFog;
            foreach(var r in mist)if(r)r.forceRenderingOff=false;
            ShaderUtil.allowAsyncCompilation=asyncShaders;
            RenderTexture.active=prev;
            foreach(var a in cast)if(a!=null&&a.graph.IsValid())a.graph.Destroy();
            if(stage)Object.DestroyImmediate(stage);
            if(rt)Object.DestroyImmediate(rt);
            if(read)Object.DestroyImmediate(read);
            foreach(var obj in garbage)Object.DestroyImmediate(obj);
            if(live)Note(complete?"Finished":"Interrupted");
        }
    }
}
