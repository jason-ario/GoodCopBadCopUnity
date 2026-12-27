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
    Actor l,w,s,g,partner,arms;
    Transform torch,torchGrip,cardGrip;
    Light violet,spill;
    Transform permit;
    Transform[] growths;
    V[] growthScale;
    readonly (Mesh mesh,Transform surface,int vertex)[] anchors=new (Mesh,Transform,int)[2];
    MeshRenderer faceSurface;
    Quaternion restHead;
    readonly MaterialPropertyBlock worm=new();
    readonly Vector4[] points=new Vector4[16],sides=new Vector4[16],bounds=new Vector4[2];
    void ReplaceLasha(){
        restHead=Quaternion.Inverse(l.Bone(B.Head).rotation);
        foreach(var r in skins.Keys.Where(r=>r.transform.IsChildOf(l.root))){
            var surface=r.transform.Find("Surface").GetComponent<MeshRenderer>();
            var mats=surface.sharedMaterials;
            for(int i=0;i<mats.Length;i++){
                if(r.sharedMaterials[i].name.Replace(" (Instance)","")!="head")continue;
                faceSurface=surface;
                var m=new Material(mats[i]){name="head"};garbage.Add(m);
                mats[i]=m;
                r.sharedMaterials=mats;
                var face=GoodCopBadCop.Residents.ReplacementFace.Apply("Lasha",l.root.gameObject,1);
                if(!face)throw new Exception("Missing replacement face");
                garbage.Add(face);
                m.shader=Asset<Shader>("_Shaders/Character Shader.shader");
                m.mainTexture=face;
                surface.sharedMaterials=mats;
                return;
            }
        }
        throw new Exception("Missing Lasha head");
    }
    void Crawl(float t){
        var h=l.Bone(B.Head);
        var frame=h.rotation*restHead;
        // Each section follows the head's route with a delay. The tail catches
        // up during pauses, sending a contraction toward the leading tip.
        float clock=t>=32.1f?t-33.76f:t-6.08f;
        float cycle=Repeat(clock+1.12f,2.24f)-1.12f;
        float surface=SmoothStep(0,1,InverseLerp(-.85f,-.43f,cycle))*
                      (1-SmoothStep(0,1,InverseLerp(.38f,.65f,cycle)));
        for(int j=0;j<8;j++){
            float v=j/7f;
            float u=cycle-.20f*v;
            float advance=.032f*u+.017f*Ease(-.27f,.04f,u)+.012f*Ease(.27f,.45f,u);
            float y=advance-.046f*v+.012f;
            float x=-.081f+.0125f*Sin(116*y+1.0f)+.0025f*Sin(20*u)+.024f*Ease(.05f,.49f,u);
            var p=h.position+frame*new V(x,y,.11f);
            // Alternating swollen sections and narrow folds along a single ridge.
            float swell=.5f+.5f*Cos(16*clock+6*v);
            float thickness=surface*(j switch {
                0=>1.04f, 1=>.70f, 2=>.88f+.18f*swell, 3=>.66f,
                4=>.79f+.21f*swell, 5=>.59f, 6=>.66f+.16f*swell, _=>.08f
            });
            points[j]=new Vector4(p.x,p.y,p.z,thickness);
            sides[j]=frame*new V(-.48f,0,.877f);
        }
        bounds[0]=new Vector4(h.position.x,h.position.y,h.position.z,.5f);
        worm.SetVectorArray("_WormPoints",points);
        worm.SetVectorArray("_WormSides",sides);
        worm.SetVectorArray("_WormBounds",bounds);
        worm.SetVector("_WormParams",new Vector4(.004f,.0069f,.15f,1));
        worm.SetVector("_WormTint",new Vector4(2.23f,2.0f,1.78f,.95f));
        worm.SetVector("_WormShade",new Vector4(1.05f,.39f,0,0));
        faceSurface.SetPropertyBlock(worm);
    }
    void AttachGrowths(){
        ReplaceLasha();
        for(int i=0;i<2;i++){
            var a=s;
            var target=a.Bone(B.LeftUpperArm).position+new V(i==0?-.04f:.005f,i==0?0:.07f,.14f);
            float shortest=float.PositiveInfinity;
            foreach(var kv in skins.Where(k=>k.Key.transform.IsChildOf(a.root))){
                kv.Key.BakeMesh(kv.Value);
                var surface=kv.Key.transform.Find("Surface");
                var verts=kv.Value.vertices;
                for(int j=0;j<verts.Length;j++){
                    float d=(surface.TransformPoint(verts[j])-target).sqrMagnitude;
                    if(d>=shortest)continue;
                    anchors[i]=(kv.Value,surface,j);shortest=d;
                }
            }
        }
    }
    Transform bottle;
    GameObject chair,partnerChair;
    V chairBase;
    Light uv,key,gateLight;
    Material prints,injury;
    string info="";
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
        public Actor(GameObject stage,string name,string[] motions,bool secondPlayer=false,bool firstPerson=false)
        {
            var src=Prefab(name).GetComponentsInChildren<Animator>(true).First(a=>a.isHuman);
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
        public void Pose(V pos,float yaw,float t,float blend=0,float second=0,bool seat=false){
            root.SetPositionAndRotation(pos,Quaternion.Euler(0,yaw,0));
            for(int i=0;i<clips.Count;i++){
                var p=clips[i];p.SetTime(Repeat(i==0?t:second,p.GetAnimationClip().length));
                mixer.SetInputWeight(i,i==0?1-blend:blend);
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
        stage=new GameObject("Second Suspect • temporary shoot"){hideFlags=HideFlags.HideAndDontSave};
        stage.SetActive(false);
        cam=Node("Lens").AddComponent<Camera>();
        var source=Camera.main;
        cam.CopyFrom(source);cam.enabled=false;cam.nearClipPlane=.025f;
        cam.cullingMask|=1;
        var data=cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing=true;data.volumeLayerMask=source.GetUniversalAdditionalCameraData().volumeLayerMask;
        rt=new RenderTexture(width,width*16/9,24);read=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        cam.targetTexture=rt;cam.aspect=9f/16;cam.usePhysicalProperties=false;cam.ResetProjectionMatrix();
        l=new Actor(stage,"Characters/NPCs/Suspect_Lasha",new[]{"Drunk Idle Variation.fbx","Walking.anim"});
        w=new Actor(stage,"Characters/NPCs/Suspect_Tina",new[]{"Female Standing Pose.fbx","Walking.anim"});
        s=new Actor(stage,"Characters/NPCs/Suspect_Sandro",new[]{"Breathing Idle.anim","Walking.anim"});
        g=new Actor(stage,"Game Systems/Player",new[]{"Sitting Idle (1).fbx"});
        partner=new Actor(stage,"Game Systems/Player",new[]{"Sitting Idle (1).fbx"},true);
        arms=new Actor(stage,"Game Systems/Player",new[]{"Holding Flashlight.anim","Holding ID Card.anim"},false,true);
        var mounts=arms.root.GetComponentsInChildren<Transform>(true);
        torchGrip=mounts.First(o=>o.name=="Flashlight (1)");
        cardGrip=mounts.First(o=>o.name=="ID_card");
        Transform Art(GameObject prefab,Transform parent){
            var mesh=prefab.GetComponentInChildren<MeshFilter>(true);
            var o=Node(mesh.name+" • art");
            o.transform.SetParent(parent,false);
            o.AddComponent<MeshFilter>().sharedMesh=mesh.sharedMesh;
            o.AddComponent<MeshRenderer>().sharedMaterials=mesh.GetComponent<MeshRenderer>().sharedMaterials;
            return o.transform;
        }
        var lampAsset=Prefab("Equipment/Pickups/Flashlight");
        torch=Art(lampAsset,torchGrip);
        var lens=lampAsset.GetComponentsInChildren<Light>(true).First(o=>o.name=="UV light");
        violet=Node("Inspection beam").AddComponent<Light>();violet.type=LightType.Spot;
        violet.color=lens.color;violet.range=lens.range;violet.spotAngle=26;violet.innerSpotAngle=13;
        spill=Node("UV lens").AddComponent<Light>();
        spill.range=.25f;spill.color=new Color(.27f,.11f,1);spill.intensity=.05f;
        permit=Node("Tina permit").transform;
        var plate=new Mesh();garbage.Add(plate);
        plate.vertices=new[]{new V(-.5f,-.295f),new V(.5f,-.295f),new V(.5f,.295f),new V(-.5f,.295f)};
        plate.uv=new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up};
        plate.triangles=new[]{0,2,1,0,3,2};plate.RecalculateNormals();
        var photo=new Texture2D(2,2);garbage.Add(photo);
        photo.LoadImage(File.ReadAllBytes("Docs/Marketing/TikTok/SecondSuspect/Tina-ID.png"));
        var stock=new Material(Shader.Find("Universal Render Pipeline/Unlit"));garbage.Add(stock);
        stock.mainTexture=photo;
        permit.gameObject.AddComponent<MeshFilter>().sharedMesh=plate;
        permit.gameObject.AddComponent<MeshRenderer>().sharedMaterial=stock;
        var warm=Node("Desk practical").AddComponent<Light>();
        warm.transform.position=new V(1.9f,3.08f,-12.37f);warm.range=3.3f;warm.color=new Color(1,.72f,.44f);warm.intensity=1.5f;
        var rim=Node("Amber interior").AddComponent<Light>();
        rim.transform.position=new V(.68f,2.5f,-13.62f);rim.range=3.35f;rim.color=new Color(1,.57f,.28f);rim.intensity=1.7f;
        growths=new Transform[2];growthScale=new V[2];
        for(int j0=0;j0<2;j0++){
            var tumorAsset=Prefab("Characters/Anomalies/Tumor "+(j0+3));
            var tr=growths[j0]=Art(tumorAsset,s.root);
            var d=tr.GetComponent<MeshFilter>().sharedMesh.bounds.size;
            growthScale[j0]=V.one*(new[]{.33f,.18f}[j0]/Max(d.x,d.y,d.z));
            tr.localRotation=tumorAsset.transform.localRotation;
        }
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
        var prop=Prefab("Equipment/Pickups/Vodka Bottle Pickup");
        bottle=Node("Evidence").transform;
        bottle.gameObject.AddComponent<MeshFilter>().sharedMesh=prop.GetComponent<MeshFilter>().sharedMesh;
        bottle.gameObject.AddComponent<MeshRenderer>().sharedMaterials=prop.GetComponent<MeshRenderer>().sharedMaterials;
        bottle.localScale=prop.transform.localScale;
        uv=Node("UV").AddComponent<Light>();uv.range=1;uv.color=new Color(.26f,.12f,1);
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
            var handle=Node("Stamp");
            handle.transform.SetPositionAndRotation(art.transform.position,art.transform.rotation);
            handle.transform.localScale=art.transform.lossyScale;
            handle.AddComponent<MeshFilter>().sharedMesh=art.GetComponent<MeshFilter>().sharedMesh;
            handle.AddComponent<MeshRenderer>().sharedMaterial=Asset<Material>("_Models/ink-pad-and-rubber-stamp/source/"+new[]{"Green stampl 2","Yellow Stamp","Red Stamp"}[j++]+".mat");
        }
        foreach(var x in new[]{7.32f,9.96f,12.72f}){
            var fill=Node("Lane practical").AddComponent<Light>();
            fill.transform.position=new V(x-1.32f,2.86f,-8.51f);fill.range=2.95f;fill.intensity=1.4f;
        }
        var lamp=Node("Counter bounce").AddComponent<Light>();lamp.color=new Color(1,.81f,.61f);
        lamp.transform.position=new V(1.89f,1.91f,-10.85f);lamp.range=1.85f;lamp.intensity=.36f;
        gateLight=Node("Gate fill").AddComponent<Light>();
        gateLight.transform.position=new V(-2.65f,2.9f,-8.73f);
        gateLight.color=new Color(.83f,.92f,1);gateLight.range=2.6f;
        key=Node("Queue fill").AddComponent<Light>();key.range=4;key.color=new Color(.83f,.92f,1);
        var shader=ShaderUtil.CreateShaderAsset(File.ReadAllText("Tools/Unity/SecondSuspect/Evidence.shader"));
        garbage.Add(shader);
        ShaderUtil.allowAsyncCompilation=false;
        Material Trace(float wound){
            var m=new Material(shader);garbage.Add(m);
            m.SetTexture("_Blood",Asset<Texture2D>("_Textures/Blood/blood-splatter-png-44456.png"));
            m.SetFloat("_Wound",wound);return m;
        }
        prints=Trace(0);injury=Trace(1);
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
            bool hands=r.transform.IsChildOf(w.root);
            if(hands||r.transform.IsChildOf(s.root)){
                var trace=Node("Evidence");
                trace.transform.SetParent(skin.transform,false);
                trace.AddComponent<MeshFilter>().sharedMesh=m;
                var ink=trace.AddComponent<MeshRenderer>();
                ink.sharedMaterials=Enumerable.Repeat(hands?prints:injury,r.sharedMaterials.Length).ToArray();
                ink.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }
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
                    info+=src.width+">"+tex.width+" ";
                }
                if(!copies.TryGetValue(m,out var copy)){
                    copy=new Material(m);garbage.Add(copy);copy.mainTexture=tex;copies[m]=copy;
                }
                mats[i]=copy;
            }
            r.sharedMaterials=mats;
        }
        foreach(var a in new[]{l,w,s,g,partner}){
            a.Pose(V.zero,0,0);
            info+=a.anim.name+" "+a.Head+" "+a.Hand(true)+" "+a.root.localScale+";";
        }
    }
    // Camera offsets are relative to the face, looking toward the yard at positive Z.
    void Frame(V aim,V offset,float fov,float roll=0){
        cam.transform.position=aim+offset;
        cam.transform.LookAt(aim);cam.transform.Rotate(0,0,roll);
        cam.fieldOfView=fov;
    }
    static readonly V mark=new V(1.82f,-.11f,-9.22f);
    void HoldBottle(float sh,float wob){
        var wrist=l.Bone(B.RightHand);
        var knuckle=l.Bone(B.RightMiddleProximal);
        var top=l.Bone(B.RightIndexProximal);
        var bottom=l.Bone(B.RightLittleProximal);
        Quaternion grip=Quaternion.Euler(5*sh,8+6*sh,6*wob-4);
        Quaternion local=Quaternion.LookRotation(knuckle.position-wrist.position,top.position-bottom.position);
        wrist.rotation=grip*Quaternion.LookRotation(V.back,V.up)*Quaternion.Inverse(local)*wrist.rotation;
        var mid=knuckle.position;
        var center=mid+grip*new V(.053f,0,.015f);
        foreach(var f in new[]{B.RightIndexProximal,B.RightMiddleProximal,B.RightRingProximal,B.RightLittleProximal}){
            var first=l.Bone(f);var second=l.Bone(f+1);var third=l.Bone(f+2);
            first.rotation=Quaternion.FromToRotation(second.position-first.position,grip*new V(.8f,0,-.7f))*first.rotation;
            second.rotation=Quaternion.FromToRotation(third.position-second.position,grip*new V(1,0,.35f))*second.rotation;
            third.rotation=Quaternion.AngleAxis(-52,grip*V.up)*third.rotation;
        }
        bottle.rotation=grip*Quaternion.Euler(0,146,0);
        bottle.position=center-grip*V.up*.147f;
        bottle.position+=bottle.position-bottle.GetComponent<Renderer>().bounds.center;
        var thumb=l.Bone(B.RightThumbProximal);
        var joint=l.Bone(B.RightThumbIntermediate);
        var tip=l.Bone(B.RightThumbDistal);
        thumb.rotation=Quaternion.FromToRotation(joint.position-thumb.position,grip*new V(.93f,.21f,-.48f))*thumb.rotation;
        joint.rotation=Quaternion.FromToRotation(tip.position-joint.position,grip*new V(1,-.18f,-.34f))*joint.rotation;
    }
    // Map the performance beats to the un-stretched PQK recording.
    static readonly float[] narration={0,2.48f,2.58f,3.90f,5.95f,8.98f,10.74f,13.04f,15.80f,17.50f,19.01f,20.90f,23.12f,25.03f,27.36f,29.78f,32.10f,34.82f,37.05f,38.02f,40.20f};
    static readonly float[] performance={0,2.66f,2.76f,4,6.24f,8.99f,11,13.1f,15.98f,17.55f,19.25f,21,23.1f,24.98f,27.93f,31.65f,33.8f,36.05f,38.1f,39.02f,41.60f};
    static float PerformanceTime(float seconds){
        for(int i=1;i<narration.Length;i++)
            if(seconds<=narration[i])return Lerp(performance[i-1],performance[i],InverseLerp(narration[i-1],narration[i],seconds));
        return performance[performance.Length-1];
    }
    void Shot(float t,float voice){
        // Camera cues follow PQK word onsets, independently of the body animation clock.
        float Cue(float a,float b)=>Ease(a,b,voice);
        float Hold(float a,float b,float c,float d)=>Beat(voice,a,b,c,d);
        float S(float a,float b)=>Ease(a,b,t);
        float F(float a,float b,float c,float d)=>Beat(t,a,b,c,d);
        cam.nearClipPlane=.035f;
        float sh=Sin(t*3.27f),breath=Sin(t*5.6f);
        bool line=t<2.16f;
        bool final=t>=33.8f;
        bool L=t<13.1f||final&&t<36.05f;
        bool W=t>=13.1f&&t<23.1f||final&&t>=36.05f&&t<38.1f;
        bool accuser=t>=23.1f&&t<33.8f||final&&t>=38.1f&&t<39;
        l.root.gameObject.SetActive(L);w.root.gameObject.SetActive(line||W||accuser);
        s.root.gameObject.SetActive(line||accuser);
        bool arrivalView=t>=4&&!final;
        float entranceClock=voice-(L?3.90f:W?13.04f:23.12f);
        bool behind=arrivalView&&entranceClock<1.23f;
        bool seated=t<4||t>=39;
        float seatX=behind?1.04f:1.82f;
        float partnerX=seatX+1.56f;
        g.root.gameObject.SetActive(seated||behind);
        partner.root.gameObject.SetActive(seated||behind);
        partnerChair.SetActive(partner.root.gameObject.activeSelf);
        chair.transform.position=chairBase+V.right*(seatX-1.82f);
        partnerChair.transform.position=chairBase+V.right*(partnerX-1.82f);
        if(partner.root.gameObject.activeSelf){
            float follow=Ease(.34f,.89f,entranceClock);
            partner.Pose(new V(partnerX,.91f,-12.14f),-9,t*.53f+.65f,0,0,true);
            partner.Turn(B.Spine,8+2*breath,5*sh,3*Sin(t*3));
            partner.Turn(B.Chest,3,behind?9-13*follow:-12,1);
            partner.Turn(B.Head,-10+2*sh,behind?25-32*follow:-24+6*sh,-4);
            partner.Reach(true,new V(partnerX+.27f,1.49f,-11.36f),1);
            partner.Reach(false,new V(partnerX-.36f,1.52f+.046f*sh,-11.45f),1);
        }
        chair.SetActive(g.root.gameObject.activeSelf);
        float e=t-(L?4:W?13.1f:23.1f);
        float u0=Clamp01(e/.54f);
        var arrival=mark+V.right*(1.8f*(1-u0)*(1-.42f*u0));
        float yaw=270-90*Ease(.46f,.89f,e), walk=1-Ease(.36f,.84f,e);
        float wob=Sin(t*4.1f);
        if(L){
            l.Pose(arrival,yaw,t*.91f,walk,e*1.55f);
            l.Turn(B.Spine,6+4*wob,6*sh,8*wob);
            l.Turn(B.Head,-17+7*sh-11*S(6,7),9*wob,5*breath);
            l.Turn(B.Chest,-6*F(7,7.6f,8.4f,8.9f),6*wob,3*sh);
            var palm=l.Head+new V(.34f+.07f*sh,-.54f+.06f*breath,-.57f);
            l.Reach(false,palm,F(6.65f,7.6f,8.2f,8.87f));
            float lift=F(8.25f,9.13f,10.9f,11.75f)+Hold(31.9f,32.44f,33.24f,34.08f);
            l.Reach(true,l.Head+new V(-.29f,-.49f+.03f*wob,-.57f),lift);
            HoldBottle(sh,wob);
        }
        bottle.gameObject.SetActive(L);
        float look=F(26,26.45f,27.6f,28.2f);
        float raise=F(16.9f,18.18f,20.56f,20.99f)+F(28.05f,28.77f,31.2f,31.8f)+Hold(34.64f,35.16f,36.63f,37.12f);
        if(w.root.gameObject.activeSelf){
            var at=accuser?new V(-3.44f,-.11f,-8.10f):arrival;
            w.Pose(at,accuser?121: yaw,t*.81f,accuser?0:walk,e*1.6f);
            w.Turn(B.Spine,5+2*sh,8*look+4*sh,2*breath);
            w.Turn(B.Head,3*breath+14*raise-5*S(30.3f,31),Sin(t*2)*6-28*look+13*Sin(t*11)*F(28,28.4f,29.3f,29.7f),-9*F(15,16,16.7f,17.3f)+5*sh);
            w.Reach(true,w.Head+w.root.TransformDirection(.14f,-.6f+sh*.024f,.57f),raise);
            w.Reach(false,w.Head+w.root.TransformDirection(-.15f,-.57f+breath*.025f,.55f),raise);
            foreach(bool right in new[]{false,true}){
                var h=w.Bone(right?B.RightHand:B.LeftHand);
                var axis=h.position-w.Bone(right?B.RightLowerArm:B.LeftLowerArm).position;
                h.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(axis,new V(right?.22f:-.22f,.97f,-.28f)),raise)*h.rotation;
            }
        }
        float point=F(25.12f,25.64f,27.56f,28.7f);
        if(s.root.gameObject.activeSelf){
            s.Pose(arrival,yaw+26*point,t,walk,e*1.45f);
            s.Turn(B.Spine,13+3*breath-8*point,7*sh+22*point,-10+3*sh);
            s.Turn(B.Head,-9+4*breath+6*Sin(11*t)*F(25,25.2f,25.5f,25.8f),46*F(24.95f,25.4f,26.57f,27.24f),4*sh);
            s.Reach(false,s.Bone(B.Chest).position+s.root.TransformDirection(-.16f,.04f,.29f),.98f);
            var shoulder=s.Bone(B.RightUpperArm);
            var dir=(w.Head-V.up*.42f-shoulder.position).normalized;
            s.Reach(true,shoulder.position+dir*1.25f,point);
            var finger=s.Bone(B.RightIndexProximal);
            if(finger){
                var h=s.Bone(B.RightHand);
                h.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(finger.position-h.position,dir),point)*h.rotation;
                var tip=s.Bone(B.RightIndexDistal);
                if(tip)finger.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(tip.position-finger.position,dir),point)*finger.rotation;
                foreach(var b in new[]{B.RightMiddleProximal,B.RightRingProximal,B.RightLittleProximal})
                    if(s.Bone(b))s.Bone(b).Rotate(0,0,66*point);
            }
        }
        if(g.root.gameObject.activeSelf){
            float lean=F(1.9f,2.86f,3.5f,4.19f)+F(39.1f,40.35f,41.2f,42);
            g.Pose(new V(seatX,.91f,-12.14f),0,t*.6f,0,0,true);
            float left=F(2.46f,2.97f,4,4.2f);
            g.Turn(B.Spine,6*lean+1*breath,8*sh,3*sh);
            g.Turn(B.Chest,6*lean,-7*sh-32*left,0);
            g.Turn(B.Head,-10-5*lean+6*left+-6*Cue(38.3f,39.35f),-3*sh-40*left,-11*lean+7*left);
            // The desk top is at Y=1.31. Brace the wrist over it, elbow behind the lip.
            float plant=final?Cue(38.08f,38.48f):Cue(1.98f,2.44f);
            g.Reach(true,new V(seatX+.34f,1.57f-.070f*plant,-11.36f-.07f*plant),1);
            void Palm(bool right,float weight){
                var h=g.Bone(right?B.RightHand:B.LeftHand);
                var m=g.Bone(right?B.RightMiddleProximal:B.LeftMiddleProximal);
                var index=g.Bone(right?B.RightIndexProximal:B.LeftIndexProximal);
                var little=g.Bone(right?B.RightLittleProximal:B.LeftLittleProximal);
                if(!m||!index||!little)return;
                var original=Quaternion.LookRotation(m.position-h.position,index.position-little.position);
                var face=Quaternion.LookRotation(new V(right?-.32f:.32f,-.10f,1),right?V.left:V.right);
                h.rotation=Quaternion.Slerp(Quaternion.identity,face*Quaternion.Inverse(original),weight)*h.rotation;
            }
            Palm(true,1);
            // Lift from the counter, accent the stressed syllable, then ease the wrist back.
            float gesture=F(2.51f,2.96f,3.62f,4.07f)+Hold(38.08f,38.55f,39.18f,39.82f);
            float jab=F(2.95f,3.17f,3.23f,3.63f);
            var handTarget=g.Head+new V(-.38f-.15f*jab,-.345f+.073f*jab,.23f-.03f*jab);
            if(final)handTarget=g.Head+new V(-.24f,-.18f,.56f+.075f*Cue(38.55f,38.78f));
            g.Reach(false,V.Lerp(new V(seatX-.33f,1.52f,-11.4f),handTarget,gesture),1);
            Palm(false,1-gesture);
            if(gesture>0){
                var wrist=g.Bone(B.LeftHand);
                var index=g.Bone(B.LeftIndexProximal);
                var pinky=g.Bone(B.LeftLittleProximal);
                if(index&&pinky){
                    var pose=Quaternion.LookRotation((index.position+pinky.position)*.5f-wrist.position,index.position-pinky.position);
                    var target=Quaternion.LookRotation(final?new V(.21f,.2f,1):new V(-1,.40f+.11f*jab,-.3f),V.up);
                    wrist.rotation=Quaternion.Slerp(Quaternion.identity,target*Quaternion.Inverse(pose),gesture)*wrist.rotation;
                    var next=g.Bone(B.LeftIndexIntermediate);
                    var pointing=final?new V(.43f,.29f,1):new V(-1,.53f+.12f*jab,.12f);
                    index.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(next.position-index.position,pointing),gesture)*index.rotation;
                    foreach(var f in new[]{B.LeftMiddleProximal,B.LeftRingProximal,B.LeftLittleProximal}){
                        var a=g.Bone(f);var b=g.Bone(f+1);var c=g.Bone(f+2);
                        var inward=target*new V(.83f,-.55f,0);
                        a.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(b.position-a.position,inward+target*V.forward*.6f),gesture)*a.rotation;
                        b.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(c.position-b.position,inward*.3f-target*V.forward),gesture)*b.rotation;
                    }
                }
            }
        }
        uv.enabled=t>=17.68f&&t<21||voice>=35.20f&&t<38.1f;
        if(uv.enabled){
            uv.transform.position=(w.Hand(true)+w.Hand(false))*.5f+new V(.35f*Sin(t*4),.08f,-.33f);
            uv.intensity=1.15f;
        }
        if(line){
            // The queue runs down the right-hand fenced chute. Retreat on its centreline.
            l.Pose(new V(8.46f,-.11f,-8.82f),-90,1,0,0);
            l.Turn(B.Head,-14,0,0);
            w.Pose(new V(10.16f,-.11f,-8.82f),-90,0);
            s.Pose(new V(11.86f,-.11f,-8.82f),-90,t*.6f);
            bottle.gameObject.SetActive(false);
            float turn=Cue(1.36f,1.90f);
            float lane=Lerp(10.48f-1.11f*t-1.57f*t*t,11.34f-3.25f*t-1.41f*t*t,S(.86f,1.54f));
            var pos=new V(Max(1.82f,lane),2.13f-.26f*S(0,1.45f),-8.82f);
            pos=V.Lerp(pos,new V(1.82f,2.06f,-9.6f),turn);
            cam.transform.SetPositionAndRotation(pos,Quaternion.Euler(2+3.4f*turn,90+90*turn,0));
            cam.fieldOfView=74-15*turn;
            // The lens backs through the torsos. Cull only back faces behind the near plane.
            foreach(var a in new[]{l,w,s}){
                bool crossed=pos.x<a.Bone(B.Chest).position.x-.38f;
                a.root.gameObject.SetActive(crossed);
            }
        }else if(t>=2.66f&&t<4){
            float u=.6f*Cue(2.58f,3.56f)+.4f*Cue(2.47f,3.90f);
            Frame(g.Head-V.up*.19f,new V(-1.29f+.20f*u,.21f,.48f-.10f*u),55-4*u);
        }else if(t<4){
            float u=Cue(2.01f,2.58f);
            var pos=V.Lerp(new V(1.82f,2.06f,-9.6f),g.Head+new V(-.03f,.06f,1.28f),u);
            var aim=V.Lerp(new V(1.82f,1.82f,-12.14f),g.Head-V.up*.18f,u);
            Frame(aim,pos-aim,59-7*u);
        }else if(t>=39){
            float emphasis=Cue(38.02f,38.67f), stare=Cue(39.05f,39.56f);
            var pos=g.Head+new V(.32f-.52f*emphasis+.20f*stare,.03f+.15f*emphasis-.15f*stare,2.10f-.62f*emphasis-.49f*stare);
            var aim=g.Head-V.up*(.29f-.09f*emphasis-.14f*stare);
            Frame(aim,pos-aim,56-6*emphasis-9*stare,4*(1-emphasis));
        }else if(final){
            // Revisit a clue, then the person the viewer just judged.
            if(L){
                float turn=Cue(32.48f,33.26f), push=Cue(33.18f,34.78f);
                var focus=V.Lerp(bottle.GetComponent<Renderer>().bounds.center+V.up*.125f,l.Head-V.up*.14f,turn);
                var eye=new V(1.46f+.49f*turn+.21f*Cue(32.1f,34.82f),2.21f+.23f*turn,-11.94f+.36f*push);
                Frame(focus,eye-focus,25+6*turn-11*push,5-8*turn+3*push);
            }else if(W){
                float up=Cue(35.54f,36.32f);
                var focus=V.Lerp((w.Hand(true)+w.Hand(false))*.5f+V.up*.09f,w.Head-V.up*.08f,up);
                var eye=new V(2.25f-.46f*up-.32f*Cue(34.82f,37.05f),2.04f+.47f*up,-11.84f);
                Frame(focus,eye-focus,22-5*up-2*Cue(34.82f,37.05f),-4+7*up);
            }else{
                float up=Cue(37.22f,37.85f);
                var focus=V.Lerp(s.Bone(B.Chest).position+new V(.12f,.10f,0),s.Head-V.up*.18f,up);
                var eye=new V(1.55f+.47f*up,2.13f+.13f*up,-11.93f);
                Frame(focus,eye-focus,22+5*up,3-5*up);
            }
        }else{
            // Start behind the chairs and travel through the clear gap between players.
            float inspect=Ease(.89f,1.48f,e)*(1-(L?Cue(10.25f,10.74f):W?Cue(20.46f,20.90f):Cue(29.12f,29.78f)));
            V aim;float lens;
            if(L){
                float close=Hold(5.27f,6.12f,6.79f,7.43f);
                float show=Cue(8.67f,9.25f), cap=Cue(9.36f,10.00f);
                var label=bottle.GetComponent<Renderer>().bounds.center+V.up*(.04f+.16f*cap);
                aim=V.Lerp(l.Head-V.up*(.31f-.19f*close),label,show);
                lens=Lerp(28-12*close,18-8*cap,show);
            }else if(W){
                float id=Hold(14.02f,14.58f,15.37f,15.87f),show=Cue(17.50f,18.55f);
                var hands=(w.Hand(true)+w.Hand(false))*.5f;
                aim=V.Lerp(w.Head-V.up*.11f,new V(1.82f,1.48f,-11.09f),id);
                aim=V.Lerp(aim,hands+V.up*.065f,show);
                lens=Lerp(Lerp(28-11*Cue(15.97f,16.89f),51,id),24-7*Cue(19.01f,20.20f),show);
            }else{
                float both=Cue(24.88f,25.86f), reply=Cue(26.75f,27.36f), palms=Hold(28.22f,28.84f,29.12f,29.52f);
                var wound=s.Bone(B.Chest).position+new V(.08f,.14f,0);
                var pair=V.Lerp(s.Head,w.Head,.23f)-V.up*.19f;
                var defense=V.Lerp(w.Head-V.up*.18f,(w.Hand(true)+w.Hand(false))*.5f+V.up*.15f,palms);
                aim=V.Lerp(V.Lerp(wound,pair,both),defense,reply);
                lens=Lerp(Lerp(26-5*Cue(24.02f,24.50f),84-6*Cue(25.83f,26.92f),both),13-1.8f*Cue(27.28f,28.49f)-1.2f*palms,reply);
            }
            float advance=Ease(-.09f,1.13f,entranceClock);
            float vote=L?Cue(10.25f,10.74f):W?Cue(20.46f,20.90f):Cue(29.12f,29.78f);
            var booth=V.Lerp(new V(1.82f,2.56f,-15.14f),new V(1.82f,2.56f,-12.75f),advance);
            // Slide toward the verdict as the three options arrive.
            float decide=L?Cue(10.47f,13.04f):W?Cue(20.63f,23.12f):Cue(29.51f,32.10f);
            booth=V.Lerp(booth,new V(1.75f+.14f*decide,2.37f-.09f*decide,-12.99f+.18f*decide),vote);
            var target=V.Lerp(mark+V.up*(2.08f-.19f*vote),aim,inspect);
            float fov=Lerp(Lerp(72,42,advance)-(3+2*decide)*vote,lens,inspect);
            float arc=L?-.21f+.42f*Cue(5,7.35f)-.32f*Cue(7.35f,9.32f)+.19f*Cue(9.32f,10.5f):
                W?.14f-.23f*Cue(14.42f,17.5f)+.20f*Cue(17.50f,20.56f):.12f-.23f*Cue(23.95f,25.28f);
            var eye=V.Lerp(booth,new V(1.82f+arc,2.45f+.046f*Sin(voice*2.4f),-12.13f+.075f*Sin(voice*2.11f)),inspect);
            if(accuser)eye=V.Lerp(eye,new V(2.73f,2.38f,-10.65f),Hold(24.88f,25.86f,29.48f,29.78f));
            Frame(target,eye-target,fov);
        }

        // Drive symptoms from the shot clock for repeatable capture.
        if(l.root.gameObject.activeSelf)Crawl(voice);
        for(int n=0;n<growths.Length;n++){
            Actor owner=s;
            if(!owner.root.gameObject.activeSelf)continue;
            growths[n].localScale=growthScale[n]*(1+.08f*Sin(8*t-n));
        }
        float sweep=Hold(17.23f,17.88f,20.32f,20.88f)+Hold(34.80f,35.16f,35.79f,36.38f);
        float card=Hold(14.04f,14.54f,15.36f,15.85f);
        arms.root.gameObject.SetActive(sweep+card>0);
        permit.gameObject.SetActive(card>0);
        violet.enabled=sweep>0&&uv.enabled;
        spill.enabled=violet.enabled;
        if(arms.root.gameObject.activeSelf){
            arms.Pose(V.zero,0,.1f,card>0?1:0,.1f);
            var grip=card>0?cardGrip:torchGrip;
            torch.gameObject.SetActive(sweep>0);
            var pivot=cam.ViewportToWorldPoint(new V(.76f+.046f*Sin(voice*4),.142f-.63f*(1-Max(card,sweep)),.68f));
            var focus=(w.Hand(true)+w.Hand(false))*.5f+V.right*(.19f*Sin(4*t));
            var rot=Quaternion.LookRotation(focus-pivot,V.up)*Quaternion.Euler(-10,-28,12);
            arms.root.rotation=rot*Quaternion.Inverse(grip.rotation)*arms.root.rotation;
            arms.root.localScale=V.one*(Tan(cam.fieldOfView*Deg2Rad*.5f)*1.13f);
            arms.root.position+=pivot-grip.position;
            var hand=arms.Bone(B.RightHand);
            var elbow=arms.Bone(B.RightLowerArm);
            var upper=arms.Bone(B.RightUpperArm);
            var pose=hand.rotation;
            var wrist=hand.position;
            upper.rotation=Quaternion.FromToRotation(elbow.position-upper.position,cam.transform.TransformDirection(-1,.83f,.6f))*upper.rotation;
            elbow.rotation=Quaternion.FromToRotation(hand.position-elbow.position,cam.transform.TransformDirection(-.85f,-.20f,1))*elbow.rotation;
            hand.rotation=pose;
            arms.root.position+=wrist-hand.position;
            arms.Bone(B.LeftUpperArm).position=cam.transform.position-cam.transform.forward*.85f;
            if(card>0){
                var knuckle=arms.Bone(B.RightMiddleProximal);
                var thumb=arms.Bone(B.RightIndexProximal);
                var little=arms.Bone(B.RightLittleProximal);
                hand.rotation=cam.transform.rotation*Quaternion.LookRotation(new V(-1,.46f,.21f),V.up)*Quaternion.Inverse(Quaternion.LookRotation(knuckle.position-hand.position,thumb.position-little.position))*hand.rotation;
                float rise=.60f*(1-card);
                var thumbTip=arms.Bone(B.RightThumbDistal);
                foreach(var finger in new[]{B.RightIndexProximal,B.RightMiddleProximal,B.RightRingProximal,B.RightLittleProximal}){
                    var baseJoint=arms.Bone(finger);var tip=arms.Bone(finger+2);
                    baseJoint.rotation=Quaternion.FromToRotation(tip.position-baseJoint.position,cam.transform.TransformDirection(-1,.16f,.18f))*baseJoint.rotation;
                }
                var thumbJoint=arms.Bone(B.RightThumbProximal);
                thumbJoint.rotation=Quaternion.FromToRotation(thumbTip.position-thumbJoint.position,cam.transform.TransformDirection(-1,.63f,-.75f))*thumbJoint.rotation;
                arms.root.position+=cam.ViewportToWorldPoint(new V(.967f,.37f-rise,.57f))-hand.position;
                float depth=cam.WorldToViewportPoint(knuckle.position).z-.032f;
                permit.position=cam.ViewportToWorldPoint(new V(.443f+.009f*sh,.48f-rise,depth));
                permit.localScale=V.one*(2*depth*Tan(cam.fieldOfView*Deg2Rad*.5f)*cam.aspect*.755f);
                permit.rotation=cam.transform.rotation*Quaternion.Euler(-4,3,3+2*breath+11*(1-card));
            }
            var muzzle=torch.TransformPoint(0,.048f,.179f);
            violet.transform.SetPositionAndRotation(muzzle,Quaternion.LookRotation(focus-muzzle));
            spill.transform.position=muzzle+rot*V.forward*.026f;
            spill.range=.29f*arms.root.localScale.x;
            spill.intensity=.21f*arms.root.localScale.x;
            violet.intensity=2.4f;
            torch.localRotation=Quaternion.Euler(0,7,0);
            if(violet.enabled)uv.intensity=.67f;
        }
        Matrix4x4 Patch(Transform bone,V center,V scale)=>Matrix4x4.TRS(center,bone.rotation,scale).inverse;
        if(w.root.gameObject.activeSelf){
            foreach(bool right in new[]{false,true}){
                var h=w.Bone(right?B.RightHand:B.LeftHand);
                var finger=w.Bone(right?B.RightMiddleProximal:B.LeftMiddleProximal);
                var center=finger?V.Lerp(h.position,finger.position,.88f):h.position;
                prints.SetMatrix(right?"_Right":"_Left",Patch(h,center,V.one*.205f));
            }
            prints.SetFloat("_Strength",uv.enabled?1:0);
        }
        if(s.root.gameObject.activeSelf){
            var chest=s.Bone(B.Chest);
            injury.SetMatrix("_Right",Patch(chest,chest.position+s.root.TransformDirection(-.16f,.13f,.21f),V.one*.31f));
            injury.SetMatrix("_Left",Patch(chest,chest.position+s.root.TransformDirection(-.15f,-.04f,.235f),V.one*.21f));
            injury.SetFloat("_Strength",1);
        }
        if(accuser&&(t<24.83f||t>=31.8f))w.root.gameObject.SetActive(false);
        float fill=Hold(26.75f,27.36f,29.12f,29.78f);
        key.transform.position=line&&t<1.72f?cam.transform.position+V.up*.44f:new V(1.31f,2.9f,-10.24f);
        key.intensity=line&&t<1.72f?0:.52f;
        gateLight.enabled=accuser;
        gateLight.intensity=F(24.8f,25.4f,31,31.71f)*Lerp(.91f,1.17f,fill);
        float drift=t<4||final?.52f:.55f*Ease(.89f,1.48f,e);
        cam.transform.Rotate(.19f*Sin(t*5)*drift,.21f*Sin(4*t)*drift,.24f*sh*drift);
    }
    static MainSceneLifetimeScope Scope(){
        if(!Application.isPlaying || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!="Main")
            throw new InvalidOperationException("Start a dedicated Main Play Mode session first.");
        return Object.FindAnyObjectByType<MainSceneLifetimeScope>();
    }
    public static string PrepareNight(){
        var scope=Scope();
        var service=scope.Container.Resolve<IEnvironmentService>();
        var model=scope.Container.Resolve<IEnvironmentModel>();
        service.SetPresetLocked(false);
        service.ApplyPreset(Asset<EnvironmentPreset>("_Data/Environments/Glacial Blue - Day.asset"));
        service.ApplyNightPreset(Asset<EnvironmentPreset>("_Data/Environments/Glacial Blue - Night.asset"));
        service.ForceSuspectProgress(1,1);
        service.SetPresetLocked(true);
        return model.CurrentPreset.CurrentValue.name+" dusk "+model.DayNightProgress.CurrentValue;
    }
    public static string Render(int width,int first,int last,int step,string folder){
        var model=Scope().Container.Resolve<IEnvironmentModel>();
        if(model.CurrentPreset.CurrentValue?.name!="Glacial Blue - Night"||model.DayNightProgress.CurrentValue<1)
            throw new InvalidOperationException("Call PrepareNight and allow the runtime lighting to settle first.");
        // A second camera in a bunker can have a local fog override. Refresh the
        // active outdoor preset through the runtime adapter for the checkpoint lens.
        Scope().Container.Resolve<IEnvironmentService>().ApplyPreset(model.CurrentPreset.CurrentValue);
        var take=new CheckpointTake();
        return take.Run(width,first,last,step,folder);
    }
    string Run(int width,int first,int last,int step,string folder){
        var xray=GameObject.Find("X ray machine");
        var snow=Object.FindAnyObjectByType<CheckpointWeather>().GetComponentsInChildren<ParticleSystem>().First(p=>p.name=="Snow");
        var hide=Object.FindObjectsByType<Renderer>().Where(r=>!r.forceRenderingOff &&
            (r.GetComponentInParent<InkStamp>()!=null || r.name=="Normal Glass" && r.transform.parent?.name=="Breakable Glass" || r.name=="CrackOverlay" || r.gameObject==snow.gameObject || r.transform.parent?.name=="Inspection bay - works through day 6" ||
            r.transform.parent?.name=="Line035" && r.name=="Light" ||
            xray && r.transform.IsChildOf(xray.transform)||r.name.StartsWith("RollingShutter") && V.Distance(r.bounds.center,mark)<4)).ToArray();
        var asyncShaders=ShaderUtil.allowAsyncCompilation;
        var labels=Object.FindObjectsByType<Canvas>().Where(c=>c.name=="InkLabel"&&c.enabled).ToArray();
        var prev=RenderTexture.active;
        try{
            foreach(var r in hide)r.forceRenderingOff=true;
            foreach(var c in labels)c.enabled=false;
            Setup(width);
            AttachGrowths();
            // Keep this runtime emitter at the booth and advance it one video frame
            // at a time, independently of the gameplay camera and capture batch size.
            var flakes=Object.Instantiate(snow,stage.transform);
            flakes.GetComponent<ParticleSystemRenderer>().forceRenderingOff=false;
            flakes.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            flakes.transform.position=new V(mark.x,snow.transform.position.y,mark.z);
            flakes.useAutoRandomSeed=false;flakes.randomSeed=1704;
            flakes.Simulate(9+first/30f,true,true,true);
            Directory.CreateDirectory(folder);
            for(int i=first;i<=last;i+=step){
                if(i>first)flakes.Simulate(step/30f,true,false,true);
                Shot(PerformanceTime(i/30f),i/30f);
                foreach(var pair in skins)if(pair.Key.gameObject.activeInHierarchy){
                    pair.Key.BakeMesh(pair.Value);
                    pair.Value.RecalculateBounds();
                    if(pair.Key.transform.IsChildOf(arms.root))
                        pair.Key.transform.Find("Surface").localScale=V.one/pair.Key.transform.lossyScale.x;
                }
                for(int n=0;n<growths.Length;n++){
                    var tr=growths[n];
                    if(!tr.gameObject.activeInHierarchy)continue;
                    var anchor=anchors[n];
                    var world=anchor.surface.TransformPoint(anchor.mesh.vertices[anchor.vertex]);
                    tr.position+=world-tr.GetComponent<Renderer>().bounds.center;
                }
                cam.Render();RenderTexture.active=rt;
                read.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);
                File.WriteAllBytes(Path.Combine(folder,i.ToString("D4")+".jpg"),read.EncodeToJPG(96));
            }
            return info;
        }catch(Exception e){return e.ToString();}
        finally{
            foreach(var r in hide)r.forceRenderingOff=false;
            foreach(var c in labels)c.enabled=true;
            ShaderUtil.allowAsyncCompilation=asyncShaders;
            RenderTexture.active=prev;
            foreach(var a in new[]{l,w,s,g,partner,arms})if(a!=null&&a.graph.IsValid())a.graph.Destroy();
            if(stage)Object.DestroyImmediate(stage);
            if(rt)Object.DestroyImmediate(rt);
            if(read)Object.DestroyImmediate(read);
            foreach(var obj in garbage)Object.DestroyImmediate(obj);
        }
    }
}
