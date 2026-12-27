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
    Actor g,partner,sister,ia,wraith,murat,chichiko,stranger;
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
        stage=new GameObject("Night Watch • temporary shoot"){hideFlags=HideFlags.HideAndDontSave};
        stage.SetActive(false);
        cam=Node("Lens").AddComponent<Camera>();
        var source=Camera.main;
        cam.CopyFrom(source);cam.enabled=false;cam.nearClipPlane=.025f;
        cam.cullingMask|=1;
        var data=cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing=true;data.volumeLayerMask=source.GetUniversalAdditionalCameraData().volumeLayerMask;
        rt=new RenderTexture(width,width*16/9,24);read=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        cam.targetTexture=rt;cam.aspect=9f/16;cam.usePhysicalProperties=false;cam.ResetProjectionMatrix();
        const string idle="Breathing Idle.anim", run="Slow Run.fbx", sit="Sitting Idle (1).fbx";
        Actor Player(bool alt)=>new Actor(stage,"Game Systems/Player",new[]{sit,idle},alt);
        Actor Citizen(string name,string pose=idle,int version=0)=>new Actor(stage,"Characters/NPCs/Suspect_"+name,
            new[]{pose,version==0?run:"Zombie Run.fbx"},variant:version);
        cast.Add(g=Player(false));
        cast.Add(partner=Player(true));
        cast.Add(sister=Citizen("Nini",idle));
        cast.Add(ia=Citizen("Ia",idle));
        cast.Add(wraith=Citizen("Ia",idle,1));
        cast.Add(murat=Citizen("Murat"));
        cast.Add(chichiko=Citizen("Chichiko"));
        cast.Add(stranger=Citizen("Shorena Variant",idle,1));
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
            var handle=Node("Stamp"); if(j==0)green=handle.transform;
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
        foreach(var a in cast)a.Pose(V.zero,0,0);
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
    static void RunAt(Actor a,V pos,float yaw,float clock,float weight=1){
        Show(a,pos,yaw,clock*.49f,weight,clock);
        // Runs have unequal knee heights. Use the supporting ankle as the ground reference.
        var lo=Min(a.Bone(B.LeftFoot).position.y,a.Bone(B.RightFoot).position.y);
        a.root.position+=V.up*Max(0,pos.y+.13f-lo)*weight;
    }
    void Chase(float t){
        float u=E(35,72),v=E(51,75);
        float x=21.4f-t*3.61f;
        float z=-8.82f;
        var p=new V(x,-.1f,z);
        if(f<23){
            RunAt(chichiko,p+new V(2.16f-f*.096f,0,.66f+.055f*E(1,19)),-91+12*E(5,21),t*1.21f+.24f);
            chichiko.Turn(B.Head,-6+3*Sin(12*t),-35*(1-E(0,13)),8);
            chichiko.Turn(B.Spine,0,-15*(1-E(0,14)),4);
        }
        if(f<46){
            RunAt(murat,p+new V(3.36f-f*.076f,0,-.63f-.09f*E(19,38)),-91-9*E(20,39),t*1.24f+.17f);
            murat.Turn(B.Head,-10,50*P(6,16,21,33),8*Sin(8*t));
            murat.Turn(B.Spine,0,25*P(5,15,22,34),-4);
        }
        // Her last lunge and the inspector share one eyeline on the cut.
        var a=wraith;
        float dist=4.49f-f*.0378f-.47f*v;
        var q=p+new V(dist,0,.07f*Cos(6*t));
        RunAt(a,q,-90,t*1.17f+.52f);
        a.Turn(B.Spine,3+8*v,0,3*Sin(11*t));
        a.Turn(B.Head,-10-4*v,5*Sin(11*t),7*Sin(8*t)-10*v);
        foreach(bool right in new[]{true,false}){
            int side=right?1:-1;
            var hand=a.Head+new V(-.64f+.23f*Cos(t*10+side),-.1f+.33f*Sin(9*t+side)+.17f*v,side*(.43f-.08f*v));
            Hand(a,right,hand,new V(-1,.49f+.49f*Sin(10*t+side),-.16f*side),new V(0,.98f,-side*.65f),new V(0,-.8f,-side),.33f+.12f*Sin(t*8+side),false,E(37+side*7,55+side*7));
        }
        var eye=p+new V(0,2.17f-.22f*E(2,21)+.051f*Sin(16*t)+u*.49f,.04f*Sin(t*8)+.19f*E(9,28)-.18f*E(28,45));
        float shake=(1-u)*3*Sin(10*t)+7*E(30,52)-13*E(52,75);
        var aim=V.Lerp(eye+new V(2.55f,-.06f+.16f*E(6,24),-.03f),a.Head-V.up*.06f,E(31,59));
        See(eye,aim,70+9*E(10,34)-19*u-7*v,shake);
        Lit(key,eye+new V(.78f,.81f,.32f),1.8f,1,.77f,.56f);
        Lit(glow,a.Head+new V(.78f,.57f,.61f),3.18f,1,.21f,.14f);
        Lit(gateLight,a.Head+new V(-1.18f,.26f,-.54f),1.75f,.67f,.84f,1);
    }
    void Shot(float t){
        f=RoundToInt(t*30);
        foreach(var a in cast)a.root.gameObject.SetActive(false);
        cam.nearClipPlane=.03f;
        green.position=greenStart;
        Lit(key,new V(1.31f,2.9f,-10.24f),.78f,.83f,.92f,1);
        glow.enabled=gateLight.enabled=false;
        if(f<77){Chase(t);return;}
        if(f>=180&&f<248){Memory(t);return;}
        Booth(t);
        if(f<180){Intro(t);return;}
        if(f<374){Demonstration(t);return;}
        Arrival(t);
    }
    V handle;
    V cue;
    // Nail and knuckle contacts use the actor's actual finger lengths.
    static V Nail(Actor a,bool right){
        var tip=a.Bone(right?B.RightIndexDistal:B.LeftIndexDistal);
        return tip.position+(tip.position-tip.parent.position).normalized*.032f;
    }
    static void Place(Actor a,bool right,V point,V direction,V across,V palm,float curl,bool index){
        var h=a.Bone(right?B.RightHand:B.LeftHand);
        Hand(a,right,point-.19f*direction.normalized,direction,across,palm,curl,index);
        var rot=h.rotation;
        var dst=h.position+(point-Nail(a,right));
        a.Reach(right,dst,1);
        h.rotation=rot;
    }
    void DeskTap(Actor a,bool right,float height,float arc=0){
        float x=right?1.35f:2.412f;
        cue=new V(x,1.347f+height,(right?-11.22f:-11.13f)-arc*.027f);
        // The palm leads and the index bends at both joints as it descends.
        var direction=new V(right?.06f:-.06f,-.74f+.29f*arc,1);
        var across=new V(right?-1:1,-.38f,.06f);
        var inward=V.Cross(direction,across).normalized*(right?1:-1);
        Hand(a,right,cue-direction.normalized*.27f,direction,across,inward,.87f,true);
        // Fold the remaining fingers into a relaxed half-fist.
        var closed=right?B.RightMiddleProximal:B.LeftMiddleProximal;
        for(int k=0;k<3;k++){
            var baseBone=a.Bone(closed+k*3);
            var middleBone=a.Bone(closed+k*3+1);
            var lastBone=a.Bone(closed+k*3+2);
            var rot=V.Cross(direction,inward).normalized;
            var axis0=Quaternion.AngleAxis(61+4*k,rot)*direction;
            var axis1=Quaternion.AngleAxis(147+5*k,rot)*direction;
            baseBone.rotation=Quaternion.FromToRotation(middleBone.position-baseBone.position,axis0)*baseBone.rotation;
            middleBone.rotation=Quaternion.FromToRotation(lastBone.position-middleBone.position,axis1)*middleBone.rotation;
            lastBone.rotation=Quaternion.AngleAxis(26,rot)*lastBone.rotation;
        }
        var thumb=a.Bone(right?B.RightThumbProximal:B.LeftThumbProximal);
        var palmjoint=a.Bone(right?B.RightThumbIntermediate:B.LeftThumbIntermediate);
        var thumbtip=a.Bone(right?B.RightThumbDistal:B.LeftThumbDistal);
        thumb.rotation=Quaternion.FromToRotation(palmjoint.position-thumb.position,direction+.41f*inward+.12f*across)*thumb.rotation;
        palmjoint.rotation=Quaternion.FromToRotation(thumbtip.position-palmjoint.position,direction+.15f*inward-.45f*across)*palmjoint.rotation;
        var h=a.Bone(right?B.RightHand:B.LeftHand);
        var tip=a.Bone(right?B.RightIndexDistal:B.LeftIndexDistal);
        var joint=tip.parent;
        var knuckle=joint.parent;
        var axis=V.Cross(direction,V.down).normalized;
        knuckle.rotation=Quaternion.AngleAxis(6+5*(1-arc),axis)*knuckle.rotation;
        joint.rotation=Quaternion.AngleAxis(10+7*(1-arc),axis)*joint.rotation;
        tip.rotation=Quaternion.AngleAxis(5+4*(1-arc),axis)*tip.rotation;
        var orientation=h.rotation;
        a.Reach(right,h.position+cue-Nail(a,right),1);
        h.rotation=orientation;
        cue=Nail(a,right);
    }
    // Orient the palm as a unit, then add a little more curl on the outer fingers.
    static void Relaxed(Actor a,bool right,V wrist,V end,V across,float raise,float curl){
        a.Reach(right,wrist,1);
        var rest=Quaternion.LookRotation(new V(right?-.14f:.14f,-.2f,1),right?V.left:V.right);
        var chosen=Quaternion.Slerp(rest,Quaternion.LookRotation(end,across),raise);
        var dir=chosen*V.forward;
        var side=chosen*V.up;
        var palm=V.Cross(dir,side)*(right?1:-1);
        Direct(a,right,dir,side);
        var finger=right?B.RightIndexProximal:B.LeftIndexProximal;
        for(int i=0;i<4;i++){
            var knuckle=a.Bone(finger+i*3);
            var mid=a.Bone(finger+i*3+1);
            var distal=a.Bone(finger+i*3+2);
            var spread=side*(.055f-i*.043f);
            float c=curl*(.74f+.17f*i);
            knuckle.rotation=Quaternion.FromToRotation(mid.position-knuckle.position,dir+spread+palm*(.56f*c))*knuckle.rotation;
            mid.rotation=Quaternion.FromToRotation(distal.position-mid.position,dir+spread+palm*(1.06f*c))*mid.rotation;
            distal.rotation=Quaternion.AngleAxis(6*c,side*(right?-1:1))*distal.rotation;
        }
        var thumb=a.Bone(right?B.RightThumbProximal:B.LeftThumbProximal);
        var joint=a.Bone(right?B.RightThumbIntermediate:B.LeftThumbIntermediate);
        var tip=a.Bone(right?B.RightThumbDistal:B.LeftThumbDistal);
        thumb.rotation=Quaternion.FromToRotation(joint.position-thumb.position,.71f*dir+.70f*side+.21f*palm)*thumb.rotation;
        joint.rotation=Quaternion.FromToRotation(tip.position-joint.position,.76f*dir+.45f*side+.3f*palm)*joint.rotation;
    }
    void HandToChest(){
        // Rest an open palm on his chest, leaving the other hand on the desk.
        float lift=E(75,90), release=E(126,145);
        float contact=lift-release;
        var ribs=V.Lerp(g.Bone(B.Neck).position,g.Bone(B.Chest).position,.56f);
        var rest=new V(1.38f,1.415f,-11.36f);
        var seat=ribs+new V(.167f,.018f,.229f);
        var wrist=V.Lerp(rest,seat,contact)+new V(.092f,.074f,.028f)*Sin(PI*contact);
        wrist+=new V(-.015f,.023f,-.008f)*P(111,121,125,138);
        Relaxed(g,true,wrist,new V(-1,.212f,-.067f),V.up,E(75,89)-E(128,146),.117f+.33f*Sin(PI*contact));
        Relaxed(g,false,new V(.767f,1.41f,-11.38f),V.forward,V.right,0,.11f);
    }
    void Booth(float t){
        float sway=Sin(4*t),breath=Sin(2*t);
        float none=P(75,89,99,115),me=P(104,116,126,142);
        float look=P(326,345,358,374)+E(624,644);
        float lean=P(471,490,503,524);
        float talk=P(337,346,349,366);
        float desk=Tap(465);
        float turn=P(332,341,356,376)+E(634,653);
        float nod=P(351,357,358,365);
        float quiet=E(642,662);
        chair.transform.position=chairBase+V.left*.78f;
        partnerChair.transform.position=chairBase+V.right*.78f;
        Show(g,new V(1.04f+.14f*lean,.91f,-12.14f+.115f*lean),0,t*.58f,0,0,true);
        Show(partner,new V(2.60f,.91f,-12.14f),-8,t*.54f+.41f,0,0,true);
        if(f<141){
            float uncoil=E(76,91);
            g.Turn(B.Spine,10-6*none-3*me,-4+8*uncoil-5*me,2*sway+2*me);
            g.Turn(B.Chest,4-4*none,3*me,-2*me);
            g.Turn(B.Head,-16+4*E(76,90)-5*E(94,110)+6*P(115,124,127,136),-5+8*uncoil-4*me+11*E(127,141),-10+9*uncoil+7*me-8*E(121,139));
        }else{
            g.Turn(B.Spine,7+21*lean+breath,18*look+7*lean,2*sway);
            g.Turn(B.Chest,4+6*lean,16*look,0);
            g.Turn(B.Head,-14+3*sway-8*lean,40*look+8*breath,3*sway);
        }
        partner.Turn(B.Spine,8+2*breath-5*desk,-14*turn,1+4*quiet);
        partner.Turn(B.Chest,3+3*nod,-8*turn,1);
        partner.Turn(B.Head,-10+2*sway+6*desk+14*nod,-49*turn+2*breath,3*sway+10*quiet);
        handle=green.GetComponent<Renderer>().bounds.center;
        float reach=P(472,493,514,536);
        float lift=P(493,501,510,527);
        handle+=new V(-.056f,.164f,-.105f)*lift;
        green.position+=new V(-.056f,.164f,-.105f)*lift;
        var rest=new V(1.36f,1.421f,-11.4f);
        if(f>=141)Hand(g,false,new V(.8f,1.42f,-11.44f),new V(0,-.16f,1),V.right,V.down,.14f);
        bool tapExample=f>=248&&f<335;
        if(f<141)HandToChest();
        else if(tapExample){
            float bounce=Tap(263)+Tap(294)+Tap(305);
            float liftHand=.043f*(1-P(252,262,263,265)-P(283,293,305,308))+.155f*bounce;
            DeskTap(g,true,liftHand,bounce);
        }else if(f>=472&&f<536){
            var dest=handle+new V(-.134f,.026f,-.069f);
            Hand(g,true,V.Lerp(rest,dest,reach)+V.up*.152f*Sin(reach*PI),
                new V(1,.0f,.14f+.89f*(1-E(478,490))),new V(.0f,1,0),V.forward,.29f-.198f*E(474,487)+.655f*E(487,494));
        }else{
            var target=V.Lerp(rest,new V(1.682f,1.74f,-11.53f),talk);
            var dir=V.Lerp(new V(.05f,-.185f,1),new V(1,-.3f,.09f),talk);
            Hand(g,true,target,dir,V.left+V.up*talk,V.down,.16f+.77f*talk,talk>.15f);
        }
        Hand(partner,true,new V(2.96f-.32f*turn,1.418f,-11.405f),new V(.07f,-.25f,1),V.left,V.down,.13f);
        if(f>=634){
            var nose=partner.Head+Quaternion.Euler(0,-75*turn-8,0)*new V(.031f,-.088f,.225f);
            var goal=V.Lerp(new V(2.42f,1.54f,-11.29f),nose,quiet)+new V(-.15f,.005f,-.075f)*Sin(PI*quiet);
            var dir=V.Lerp(V.forward,new V(-.17f,1,.225f),quiet);
            Place(partner,false,goal,dir,new V(.37f,0,.85f),V.right,.85f,true);
            cue=Nail(partner,false);
        }else if(f>=443&&f<472){
            float high=.029f*(1-P(450,464,466,479))+.128f*desk;
            DeskTap(partner,false,high,desk);
        }else{
            Hand(partner,false,new V(2.39f-.324f*turn,1.419f+.008f*turn,-11.41f-.12f*turn),new V(.04f-.42f*turn,-.195f,1),V.right,V.down,.13f);
        }
    }
    void Intro(float t){
        V aim;
        if(f<141){
            float widen=E(76,95),arc=E(85,137),push=E(104,133);
            float bridge=1-E(77,92);
            aim=g.Head-V.up*(.04f+.172f*widen-.051f*push+.078f*bridge);
            var eye=new V(.955f+.332f*arc,1.91f+.116f*widen-.08f*push,-10.95f+.34f*widen-.18f*push);
            See(eye,aim,33+26*widen-13*push+3*E(131,143)+6.95f*bridge,-5+6*widen+2*arc+9.6f*bridge);
            Lit(key,new V(.7f,2.38f,-10.96f),.19f,1,.8f,.64f);
        }else{
            float back=E(139,173);
            Show(stranger,mark+V.right*.13f,180,t*.95f);
            stranger.Turn(B.Spine,4+10*E(154,179),0,0);
            stranger.Turn(B.Head,-6,5*Sin(t*5),-9+14*E(155,178));
            Show(murat,mark+new V(1.52f,0,.24f),224,t*.71f);
            Show(chichiko,mark+new V(3.25f,0,.11f),250,t*.65f);
            aim=V.Lerp(new V(1.82f,1.69f,-10.99f),stranger.Head-V.up*.42f,back);
            var eye=V.Lerp(new V(1.82f,2.62f,-14.94f),new V(1.69f,2.14f,-11.96f),back);
            See(eye,aim,76-35*back-6*E(171,180),-4+6*back);
            Lit(key,new V(2.08f,2.86f,-10.61f),.71f,1,.7f,.52f);
            Lit(glow,new V(2.8f,3.5f,-8.47f),2.4f,.29f,.67f,1);
        }
    }
    void Memory(float t){
        float on=E(188,213),start=E(200,222),hit=E(222,234),outward=E(237,247);
        float wave=E(180,235),beat=hit-.41f*outward;
        var pivot=home+V.up*1.95f;
        Show(g,home+new V(-.66f,0,0),95,t*.54f,1,t*.73f);
        Show(sister,home+new V(.66f,0,.02f),-113,t*.64f);
        g.Turn(B.Spine,-4+3*Sin(t*4)+10*hit,-6,3*Sin(t*7));
        g.Turn(B.Head,16-7*start+21*hit,4,7*Cos(t*5));
        sister.Turn(B.Spine,2+7*start-9*outward,4,6*Cos(t*3));
        sister.Turn(B.Head,5+9*hit,-17*(1-on)+21*on,-9+17*start);
        foreach(var a in new[]{sister,g}){
            bool right=a==g;
            int side=right?1:-1;
            var dir=new V(side,.19f,0);
            var dst=V.Lerp(a.Head+new V(side*.28f,-.65f,-.35f),pivot+new V(-.317f*side,-.037f,-.29f),start);
            dst=V.Lerp(dst,pivot+new V(-.145f*side,-.075f,-.21f),beat);
            Hand(a,right,dst,dir,V.up,V.forward,.97f);
        }
        var focus=V.Lerp(sister.Head-V.up*.087f,pivot+V.up*.085f,E(199,219))-.07f*V.up*hit;
        var eye=home+new V(-.64f+1.12f*wave,2.13f-.2f*wave,-1.13f-1.14f*on+1.06f*E(214,245));
        See(eye,focus,45+37*on-43*E(222,246),-7+12*wave);
        Lit(key,home+new V(-.09f,2.61f,-1.08f),.83f,1,.79f,.57f);
        Lit(glow,home+new V(.02f,2.61f,1.16f),2.59f,1,.61f,.35f);
        Lit(gateLight,home+new V(1.78f,1.64f,-.41f),.91f,1,.79f,.6f);
    }
    void Demonstration(float t){
        if(f<267||f>=285&&f<309){
            bool one=f<267;
            float phase=one?E(246,267):E(283,310);
            var aim=new V(1.343f,one?1.399f:1.418f,-11.29f);
            float angle=(one?132+14*phase:300-10*phase)*Deg2Rad;
            float altitude=(one?32-18*phase:44-14*phase)*Deg2Rad;
            var offset=new V(Sin(angle)*Cos(altitude),Sin(altitude),-Cos(angle)*Cos(altitude))*(.823f-.085f*phase);
            Frame(aim,offset,50-5*phase,one?5-8*phase:-6+10*phase);
        }else if(f<285){
            float p=E(265,287);
            Show(murat,mark,180,t);
            murat.Turn(B.Head,1+13*P(266,273,274,285),5*Sin(5*t),7*Sin(t*5));
            Hand(murat,false,murat.Head+new V(.4f,-.31f+.16f*p,-.16f),V.up+V.right*Sin(18*t)*.51f,V.left,V.back,.04f);
            var aim=murat.Head-V.up*(.27f-.18f*p)+V.right*.09f;
            Frame(aim,new V(-.18f+.31f*p,.046f,-2.5f),39-12*p,6-7*p);
            Lit(glow,new V(2.81f,2.76f,-9.29f),1.4f,.11f,1,.44f);
            Lit(gateLight,new V(1.04f,2.42f,-9.82f),.8f,.38f,1,.57f);
        }else if(f<335){
            float p=E(309,332);
            var a=f<312?ia:wraith;
            Show(a,mark,180,t*.7f);
            a.Turn(B.Spine,2+16*p,-4,3*Sin(8*t));
            a.Turn(B.Head,-3-13*p,7*Sin(11*t),16-27*p);
            foreach(var right in new[]{true,false}){
                int s=right?-1:1;
                var dst=a.Head+new V(s*(.4f-.12f*p),-.18f+s*.15f+.13f*Sin(t*13+s),-.51f);
                Hand(a,right,dst,new V(-.26f*s,.94f,-.51f),new V(-s,0,.5f),V.back,.21f,false,E(309+2*s,323+2*s));
            }
            var aim=a.Head-V.up*(.21f-.19f*p);
            Frame(aim,new V(.16f-.28f*p,-.13f+.17f*p,-2.52f),36-19*p,4-12*p);
            Lit(glow,new V(2.65f,2.76f,-9.88f),2.18f,1,.034f,.02f);
            Lit(gateLight,new V(1.04f,2.42f,-9.25f),1.3f,1,.08f,.035f);
        }else{
            float move=E(335,356);
            var aim=V.Lerp(g.Head,partner.Head,.5f+.48f*move)-V.up*.158f;
            var eye=V.Lerp(new V(1.97f,2.09f,-9.75f),new V(1.55f,1.92f,-10.98f),move);
            See(eye,aim,89-45*move-8*E(352,376),-5+8*move);
        }
    }
    void Arrival(float t){
        if(f<395){
            float p=E(371,399);
            var here=new V(17.4f-(f-374)*.181f,-.11f,-8.82f);
            RunAt(sister,here,-90,t*1.31f);
            sister.Turn(B.Head,-8,9*Sin(t*8),5*Sin(t*13));
            var aim=sister.Head-V.up*(.5f-.25f*p);
            Frame(aim,new V(-2.98f+.89f*p,1.95f-2.13f*p,.41f-1.06f*p),58-5*p,11-18*p);
            Lit(key,here+new V(-1.32f,2.29f,-.1f),.44f,1,.78f,.67f);
            Lit(glow,here+new V(.96f,2.9f,-.31f),1.10f,.49f,.68f,1);
            return;
        }
        if(f<634){
            float sprint=1-E(405,424),arrive=E(391,422);
            var path=mark+new V(3.77f*(1-arrive)-.185f+.105f*E(512,541),0,.48f-.964f*E(406,427));
            RunAt(sister,path,180+90*(1-E(405,422)),t*1.22f,sprint);
            float push=P(414,425,432,448);
            float no=P(497,505,524,535);
            float point=P(524,542,565,587);
            float tap=Tap(608)+Tap(624);
            float lift=E(564,595);
            float shake=Sin(t*4);
            sister.Turn(B.Spine,4*Sin(t*8)+10*push+4*no+9*lift,-13*point,2*Cos(t*8)+5*no*Sin((f-501)*.47f));
            sister.Turn(B.Head,3-9*push+3*shake-9*lift,3*shake+30*no*Sin((f-504)*.51f)-14*point,3*Sin(t*6)-8*point+3*tap);
            if(f>=410){
                float w=E(410,424);
                foreach(bool right in new[]{true,false}){
                    float side=right?-1:1;
                    var dst=new V(path.x+.34f*side,1.88f+.101f*side-.14f*no+.075f*Sin(t*6+side),-10.344f);
                    var dir=new V(.21f*side,1,-.23f);
                    var hand=V.Lerp(sister.Hand(right),dst,w);
                    var across=new V(-side,0,0);
                    var palm=V.back;
                    float curl=.05f;
                    if(!right){
                        var indicate=sister.Head+new V(.502f,-.173f,-.589f);
                        hand=V.Lerp(hand,indicate,point);
                        dir=V.Lerp(dir,new V(.67f,-.04f,-.755f),point);
                        across=V.Lerp(across,V.up,point);
                        palm=V.Lerp(palm,V.left,point);
                        curl+=.87f*point;
                        if(lift>0){
                            var hit=new V(1.852f+.014f*Sin(t*3),2.098f+.013f*Sin(t*4)+tap*.072f,-10.396f+.257f*tap);
                            var approach=V.Lerp(hand+dir.normalized*.17f,hit,lift);
                            approach+=V.forward*.27f*Sin(lift*PI);
                            dir=V.Lerp(dir,new V(.04f,.21f+.91f*tap,-1),lift);
                            across=V.Lerp(across,V.up,lift);
                            palm=V.Lerp(palm,V.left,lift);
                            Place(sister,false,approach,dir,across,palm,.92f,true);
                            cue=Nail(sister,false);
                            continue;
                        }
                    }
                    Hand(sister,right,hand,dir,across,palm,curl,!right&&point>.18f);
                }
            }
            Lit(key,new V(1.19f,2.68f,-10.57f),.285f,1,.81f,.74f);
            Lit(glow,new V(2.3f,2.81f,-8.49f),1.33f,.21f,.55f,1);
        }
        if(f<443){
            float dolly=E(393,433);
            var eye=V.Lerp(new V(1.82f,2.6f,-14.94f),new V(1.77f,2.22f,-11.87f),dolly);
            var aim=V.Lerp(new V(1.82f,1.81f,-9.58f),sister.Head-V.up*.18f,E(410,429));
            See(eye,aim,75-45*dolly-5*E(427,445),4-7*dolly);
        }else if(f<472){
            float p=E(440,459),tail=E(460,474);
            var aim=V.Lerp(partner.Head-new V(.07f,.126f,0),new V(2.377f,1.412f,-11.198f),E(441,455));
            var eye=V.Lerp(new V(2.78f,2.21f,-10.824f),new V(2.967f,1.75f,-11.23f-.11f*tail),E(443,458));
            See(eye,aim,57+9*P(444,450,451,457)-9*p-6*tail,-4+6*p);
        }else if(f<503){
            float p=E(471,494),lift=E(492,502);
            var aim=V.Lerp(g.Hand(true),handle,.55f+.41f*p);
            Frame(aim,new V(.38f-.11f*p,.46f-.26f*p,-.52f+.09f*p),54-13*p-5*lift,6-10*p);
        }else if(f<556){
            float pt=E(524,543),zoom=E(500,524),whip=E(547,556);
            var aim=V.Lerp(sister.Head-V.up*.055f,sister.Hand(false),.746f*pt)+V.right*.344f*whip;
            var eye=new V(1.91f-.42f*zoom-.065f*pt,2.19f+.06f*pt,-12.03f-.31f*pt);
            See(eye,aim,24-7*zoom+33*pt+5*whip,-3+5*pt);
        }else if(f<576){
            var aim=partner.Head-V.up*.055f;
            float p=E(554,577);
            Frame(aim,new V(-.91f+.26f*p,.06f,.73f),51-18*p,5-8*p);
        }else if(f<634){
            float arm=E(577,602),press=E(590,634);
            float strike=Tap(608)+Tap(624);
            var aim=V.Lerp(sister.Head-V.up*.101f,new V(1.853f,2.094f,-10.373f),.29f+.39f*arm);
            var eye=new V(1.72f-.6f*arm+.2f*press,2.29f-.105f*arm,-12.18f+.32f*press);
            See(eye,aim,35-10*arm-1.5f*press+strike*1.2f,-4+8*press);
        }else{
            float a=E(632,657),lean=E(648,683);
            var aim=partner.Head-V.up*(.154f-.088f*lean);
            Frame(aim,new V(-1.14f+.36f*a,.045f+.05f*lean,.39f-.14f*a),58-14*a-8*lean,-5+9*a);
            Lit(key,partner.Head+new V(-.82f,.34f,-.18f),.20f+.18f*lean,1,.54f,.33f);
            Lit(glow,partner.Head+new V(.72f,.49f,.09f),1.12f,1,.1f,.025f);
        }
    }
    static MainSceneLifetimeScope Scope(){
        if(!Application.isPlaying || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!="Main")
            throw new InvalidOperationException("Start a dedicated Main Play Mode session first.");
        return Object.FindAnyObjectByType<MainSceneLifetimeScope>();
    }
    public static string PrepareNight()=>PrepareGlacial(1);
    public static string PrepareGlacial(int dusk){
        var scope=Scope();
        if(!QuickPlaySession.IsActive)throw new InvalidOperationException("Use a dedicated offline Quick Play session.");
        var service=scope.Container.Resolve<IEnvironmentService>();
        var model=scope.Container.Resolve<IEnvironmentModel>();
        var morning=Asset<EnvironmentPreset>("_Data/Environments/Glacial Blue - Day.asset");
        var evening=Asset<EnvironmentPreset>("_Data/Environments/Glacial Blue - Night.asset");
        service.SetPresetLocked(false);
        service.ApplyPreset(morning);
        service.ApplyNightPreset(evening);
        service.SetRainEnabled(false);
        service.ForceSuspectProgress(dusk,1);
        service.SetPresetLocked(true);
        return model.CurrentPreset.CurrentValue.name+" dusk "+model.DayNightProgress.CurrentValue;
    }
    public static string Render(int width,int first,int last,int step,string folder){
        var model=Scope().Container.Resolve<IEnvironmentModel>();
        var preset=model.CurrentPreset.CurrentValue;
        if(!QuickPlaySession.IsActive||!Scope().Container.Resolve<IEnvironmentService>().IsPresetLocked||
            !preset||!preset.name.StartsWith("Glacial Blue")||preset.airborneWeather!=AirborneWeather.Snow)
            throw new InvalidOperationException("Use PrepareGlacial in a dedicated offline Quick Play session first.");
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
            Setup(width);

            // Glacial Blue supplies the environment. Apply the Snowy preset's
            // density to this shot's copy using CheckpointWeather's scale rules.
            var flakes=Object.Instantiate(emitter,stage.transform);
            var billboards=flakes.GetComponent<ParticleSystemRenderer>();
            billboards.forceRenderingOff=false;
            billboards.maxParticleSize=.009f;
            flakes.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            float snowfall=Asset<EnvironmentPreset>("_Data/Environments/Snowy - Day.asset").snowfallMultiplier;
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
                // Keep the daylight sky steady. Reduce only the nearby practicals
                // on cuts to hands where daylight would blow out the knuckles.
                bool stampClose=f>=472&&f<503;
                bool handClose=f>=443&&f<472||f>=248&&f<267||f>=285&&f<309;
                counterBounce.intensity=stampClose?.085f:handClose?.21f:.36f;
                if(deskLamp)deskLamp.intensity=deskIntensity*(f>=443&&f<472?.19f:stampClose?.28f:f>=335&&f<374?.52f:1);
                // Recenter only on cuts so the snow stays fixed in world space during a dolly.
                int site=(f<77||f>=374&&f<395)?1:f>=180&&f<248?2:0;
                if(site!=lastSite){
                    var center=site==1?new V(22f,0,-8.82f):site==2?home:mark;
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
                cam.Render();RenderTexture.active=rt;
                flakes.SetParticles(copy,count);
                if(cue!=V.zero){
                    var uv=cam.WorldToViewportPoint(cue);
                    File.WriteAllText(Path.Combine(folder,i.ToString("D4")+".cue"),(1080*uv.x).ToString("F2")+" "+(1920*(1-uv.y)).ToString("F2")+" "+cue.ToString("F3"));
                    cue=V.zero;
                }
                read.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);
                File.WriteAllBytes(Path.Combine(folder,i.ToString("D4")+".jpg"),read.EncodeToJPG(96));
            }
            return $"{first}-{last} | {Scope().Container.Resolve<IEnvironmentModel>().CurrentPreset.CurrentValue.name} | {RenderSettings.skybox?.name}";
        }catch(Exception e){return e.ToString();}
        finally{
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
