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
using VolumetricFogAndMist2;
using Object=UnityEngine.Object;
using B=UnityEngine.HumanBodyBones;
using V=UnityEngine.Vector3;
using static UnityEngine.Mathf;

// Standalone editor shoot. Run via Unity Pipeline script run in Main, outside Play Mode.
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
    Actor l,w,s,g;
    Transform bottle;
    Light uv,key;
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
        public Actor(GameObject stage,string name,string[] motions)
        {
            var src=Prefab(name).GetComponentsInChildren<Animator>(true).First(a=>a.isHuman);
            bool player=name=="Game Systems/Player";
            if(player){
                var model=src.GetComponentsInChildren<Transform>(true).First(x=>x.name=="Giorgi 1");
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
                foreach(var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true)){
                    if(r.transform.parent!=model||!r.enabled||!r.gameObject.activeSelf)continue;
                    var copy=Copy(r.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
                    copy.sharedMesh=r.sharedMesh;copy.sharedMaterials=r.sharedMaterials;
                    copy.bones=r.bones.Select(b=>b?Copy(b):null).ToArray();copy.rootBone=Copy(r.rootBone);
                }
                var hat=model.GetComponentsInChildren<Transform>(true).First(x=>x.name=="Inspection Hat");
                foreach(var r in hat.GetComponentsInChildren<MeshRenderer>(true)){
                    var o=Copy(r.transform).gameObject;
                    o.AddComponent<MeshFilter>().sharedMesh=r.GetComponent<MeshFilter>().sharedMesh;
                    o.AddComponent<MeshRenderer>().sharedMaterials=r.sharedMaterials;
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
                var clip=AssetDatabase.LoadAllAssetsAtPath(Root+"_Animations/Character Animations/"+m).OfType<AnimationClip>().First(a=>!a.name.StartsWith("__"));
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
        var source=Prefab("Game Systems/Player").GetComponentsInChildren<Camera>(true).First(c=>c.name=="Camera");
        cam.CopyFrom(source);cam.enabled=false;cam.nearClipPlane=.025f;
        cam.cullingMask|=1;
        var data=cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing=true;data.volumeLayerMask=source.GetUniversalAdditionalCameraData().volumeLayerMask;
        rt=new RenderTexture(width,width*16/9,24);read=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        cam.targetTexture=rt;cam.aspect=9f/16;cam.usePhysicalProperties=false;cam.ResetProjectionMatrix();
        l=new Actor(stage,"Characters/NPCs/Suspect_Lasha",new[]{"Drunk Idle Variation.fbx","Walking.anim"});
        w=new Actor(stage,"Characters/NPCs/Suspect_Tina",new[]{"Female Standing Pose.fbx","Walking.anim"});
        s=new Actor(stage,"Characters/NPCs/Suspect_Soldier",new[]{"Breathing Idle.anim","Walking.anim"});
        g=new Actor(stage,"Game Systems/Player",new[]{"Sitting Idle (1).fbx"});
        var prop=Prefab("Equipment/Pickups/Vodka Bottle Pickup");
        bottle=Node("Evidence").transform;
        bottle.gameObject.AddComponent<MeshFilter>().sharedMesh=prop.GetComponent<MeshFilter>().sharedMesh;
        bottle.gameObject.AddComponent<MeshRenderer>().sharedMaterials=prop.GetComponent<MeshRenderer>().sharedMaterials;
        bottle.localScale=prop.transform.localScale;
        uv=Node("UV").AddComponent<Light>();uv.range=1;uv.color=new Color(.26f,.12f,1);
        int j=0;
        foreach(var stamp in Object.FindObjectsByType<InkStamp>().OrderBy(o=>o.transform.position.x).Take(3)){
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
            if(r.transform.IsChildOf(g.root)&&(r.name=="Cube.002"||r.name=="Cube.008"||r.name=="Cube.001"))continue;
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
        foreach(var a in new[]{l,w,s,g}){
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
    void Shot(float t){
        float S(float a,float b)=>Ease(a,b,t);
        float F(float a,float b,float c,float d)=>Beat(t,a,b,c,d);
        float sh=Sin(t*3.27f),breath=Sin(t*5.6f);
        bool line=t<2.16f;
        bool final=t>=33.8f;
        bool L=t<13.1f||final&&t<36.05f;
        bool W=t>=13.1f&&t<23.1f||final&&t>=36.05f&&t<38.1f;
        bool soldier=t>=23.1f&&t<33.8f||final&&t>=38.1f&&t<39;
        l.root.gameObject.SetActive(L);w.root.gameObject.SetActive(line||W||soldier);
        s.root.gameObject.SetActive(line||soldier);
        g.root.gameObject.SetActive(t<4||t>=39);
        float enter=S(4,5.85f);
        float wob=Sin(t*4.1f);
        if(L){
            l.Pose(mark+new V((1-enter)*.65f,0,line?.7f:(1-enter)*1.57f),180+16*(1-enter),t*.91f,1-S(5.24f,5.95f),t-.24f);
            l.Turn(B.Spine,6+4*wob,6*sh,8*wob);
            l.Turn(B.Head,-17+7*sh-11*S(6,7),9*wob,5*breath);
            l.Turn(B.Chest,-6*F(7,7.6f,8.4f,8.9f),6*wob,3*sh);
            var palm=l.Head+new V(.34f+.07f*sh,-.54f+.06f*breath,-.57f);
            l.Reach(false,palm,F(6.65f,7.6f,8.2f,8.87f));
            float lift=F(8.25f,9.22f,10.65f,11.78f);
            l.Reach(true,l.Head+new V(-.29f,-.49f+.03f*wob,-.57f),lift);
            bottle.rotation=Quaternion.Euler(7+6*sh,110,9*wob-9);
            bottle.position=l.Hand(true)+new V(0,-.07f,-.095f);
            bottle.position+=bottle.position-bottle.GetComponent<Renderer>().bounds.center;
        }
        bottle.gameObject.SetActive(L);
        float look=0;
        float raise=F(16.9f,18.18f,20.56f,21.5f)+F(36,36.61f,37.57f,38);
        if(w.root.gameObject.activeSelf){
            var at=mark+new V(1.14f*(1-S(13.1f,14.67f)),0,1.36f*(1-S(13.1f,14.67f)));
            if(line)at=mark+new V(.08f,0,2.25f);
            if(soldier)at=mark+new V(-1.83f,0,1.04f);
            w.Pose(at,soldier?133:180+42*(1-S(13.36f,14.9f)),t*.81f,line?0:1-S(14,14.74f),t);
            w.Turn(B.Spine,5+2*sh,30*look+4*sh,2*breath);
            w.Turn(B.Head,3*breath+14*raise-5*S(30.3f,31),64*look+Sin(t*2)*6-39*S(30.28f,30.83f),-9*F(15,16,16.7f,17.3f)+5*sh);
            w.Reach(true,w.Head+new V(-.12f,-.6f+sh*.024f,-.57f),raise);
            w.Reach(false,w.Head+new V(.13f,-.57f+breath*.025f,-.55f),raise);
            foreach(bool right in new[]{false,true}){
                var h=w.Bone(right?B.RightHand:B.LeftHand);
                var axis=h.position-w.Bone(right?B.RightLowerArm:B.LeftLowerArm).position;
                h.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(axis,new V(right?.22f:-.22f,.97f,-.28f)),raise)*h.rotation;
            }
        }
        float point=F(29.2f,29.92f,31.42f,32.59f);
        if(s.root.gameObject.activeSelf){
            var at=mark+new V(.94f,0,1.42f)*(1-S(23.1f,24.85f));
            if(line)at=mark+new V(.04f,0,3.86f);
            s.Pose(at,180-21*(1-S(23.33f,24.99f))+26*point,t,line?0:1-S(24.34f,24.94f),t);
            s.Turn(B.Spine,13+3*breath-8*point,7*sh+22*point,-10+3*sh);
            s.Turn(B.Head,-9+4*breath+6*Sin(11*t)*F(25,25.2f,25.5f,25.8f),52*F(28.3f,29.3f,31.23f,32.1f),4*sh);
            s.Reach(false,s.Bone(B.Chest).position+new V(-.16f,.04f,-.29f),.98f);
            var shoulder=s.Bone(B.RightUpperArm);
            var dir=(w.Head-shoulder.position).normalized;
            s.Reach(true,shoulder.position+dir*1.25f,point);
            var finger=s.Bone(B.RightIndexProximal);
            if(finger){
                var h=s.Bone(B.RightHand);
                h.rotation=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(finger.position-h.position,dir),point)*h.rotation;
                foreach(var b in new[]{B.RightMiddleProximal,B.RightRingProximal,B.RightLittleProximal})
                    if(s.Bone(b))s.Bone(b).Rotate(0,0,66*point);
            }
        }
        if(g.root.gameObject.activeSelf){
            float lean=F(1.9f,2.86f,3.5f,4.19f)+F(39.1f,40.35f,41.2f,42);
            g.Pose(new V(1.82f,.91f,-12.14f),0,t*.6f,0,0,true);
            g.Turn(B.Spine,6*lean+1*breath,8*sh,3*sh);
            g.Turn(B.Chest,6*lean,-7*sh,0);
            g.Turn(B.Head,-13-7*lean+10*F(40.2f,40.56f,40.64f,41),-3*sh,-11*lean);
            g.Reach(true,g.Head+new V(.145f,-.22f+.06f*breath,.49f),.66f+.34f*lean);
            g.Reach(false,new V(1.5f,1.57f,-11.29f),.95f);
        }
        uv.enabled=t>=17.68f&&t<21||t>=36.58f&&t<38.1f;
        if(uv.enabled){
            uv.transform.position=(w.Hand(true)+w.Hand(false))*.5f+new V(.35f*Sin(t*4),.08f,-.33f);
            uv.intensity=1.15f;
        }
        if(line){
            // The queue runs down the right-hand fenced chute. Retreat on its centreline.
            l.Pose(new V(7.32f,-.11f,-8.82f),-90,1,1,.19f);
            w.Pose(new V(9.96f,-.11f,-8.82f),-90,0);
            s.Pose(new V(12.72f,-.11f,-8.82f),-90,t*.6f);
            bottle.gameObject.SetActive(false);
            float turn=S(1.44f,2.09f);
            var pos=new V(Max(1.82f,11.04f-5.44f*t),2.13f-.26f*S(0,1.45f),-8.82f);
            pos=V.Lerp(pos,new V(1.82f,1.85f,-9.06f),turn);
            cam.transform.SetPositionAndRotation(pos,Quaternion.Euler(2-2*turn,90+90*turn,0));
            cam.fieldOfView=74-15*turn;
        }else if(t<4||t>=39){
            float u=t<4?S(2.16f,3.76f):S(39,41.5f);
            var pos=V.Lerp(new V(1.82f,1.85f,-9.06f),g.Head+new V(-.03f,.06f,1.53f),u);
            var aim=V.Lerp(new V(1.82f,1.85f,-12.14f),g.Head-V.up*.23f,u);
            Frame(aim,pos-aim,59-7*u,-3*u);
        }else if(t<6.25f){
            Frame(l.Head-V.up*Lerp(.57f,.24f,enter),new V(-.47f+.71f*enter,.08f,-2.28f+1.18f*enter),62,-6*wob);
        }else if(t<9){
            var u=S(6.25f,9);Frame(l.Head-V.up*(.18f+.22f*u),new V(.48f-.9f*u,.09f,-.87f-.43f*u),52+10*u,4*sh);
        }else if(t<11){
            var u=S(9,10.86f);Frame(bottle.GetComponent<Renderer>().bounds.center+V.up*(.04f+.12f*u),new V(-.18f+.29f*u,.12f,-.78f+.38f*u),46,6-11*u);
        }else if(t>=13.1f&&t<17.66f){
            float u=S(13.1f,16.9f);
            Frame(w.Head-V.up*(.43f-.34f*u),new V(-1.06f+1.21f*u,.11f,-1.49f+.68f*u),63-16*u,3*sh);
        }else if(t>=17.66f&&t<21){
            float u=S(17.66f,20.87f);
            var hands=(w.Hand(true)+w.Hand(false))*.5f;
            Frame(hands+V.up*.07f,new V(.21f-.37f*u,.15f,-.89f+.18f*u),52,3*sh);
        }else if(t>=23.1f&&t<27.55f){
            float u=S(23.1f,27.5f);
            Frame(s.Head-V.up*(.58f-.3f*u),new V(.6f-1.05f*u,.12f,-2.43f+1.48f*u),61,-5*sh);
        }else if(t>=27.55f&&t<30.46f){
            float u=S(28.71f,30.46f);
            Frame(s.Head+new V(-.85f*u,-.09f-.29f*u,0),new V(.11f,.04f,-.89f-3.18f*u),45+17*u);
        }else if(t>=30.46f&&t<31.65f){
            Frame(w.Head-V.up*.14f,new V(.85f,.04f,-1.28f+.21f*S(30.46f,31.65f)),52,-5);
        }else if(final){
            var a=L?l:W?w:s;
            Frame(a.Head-V.up*.21f,new V(.56f*sh,.08f,-1.22f+.16f*breath),52,3*sh);
        }else{
            var a=L?l:W?w:s;
            Frame(new V(1.82f,2.05f,-9.3f),new V(0,.65f,-3.55f+.04f*sh),44);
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
            injury.SetMatrix("_Right",Patch(chest,chest.position+s.root.TransformDirection(-.18f,.125f,.21f),V.one*.31f));
            injury.SetMatrix("_Left",Patch(chest,chest.position+s.root.TransformDirection(-.15f,-.04f,.235f),V.one*.21f));
            injury.SetFloat("_Strength",1);
        }
        key.transform.position=line&&t<1.72f?cam.transform.position+V.up*.44f:
            t>=29.2f&&t<31.7f?new V(.55f,2.88f,-9.58f):new V(1.31f,2.9f,-10.24f);
        key.intensity=line&&t<1.72f?0:t>=29.2f&&t<31.7f?1.65f:.52f;
        cam.transform.Rotate(.19f*Sin(t*5),.21f*Sin(4*t),.24f*sh);
    }
    public static string Render(int width,int first,int last,int step,string folder){
        if(EditorApplication.isPlayingOrWillChangePlaymode||UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!="Main")return "Open Main in Edit Mode.";
        var take=new CheckpointTake();
        return take.Run(width,first,last,step,folder);
    }
    string Run(int width,int first,int last,int step,string folder){
        var xray=GameObject.Find("X ray machine");
        var hide=Object.FindObjectsByType<Renderer>().Where(r=>!r.forceRenderingOff &&
            (xray && r.transform.IsChildOf(xray.transform)||r.name.StartsWith("RollingShutter") && V.Distance(r.bounds.center,mark)<4)).ToArray();
        var asyncShaders=ShaderUtil.allowAsyncCompilation;
        var labels=Object.FindObjectsByType<Canvas>().Where(c=>c.name=="InkLabel"&&c.enabled).ToArray();
        var prev=RenderTexture.active;
        var fog=Object.FindObjectsByType<VolumetricFog>().FirstOrDefault();
        var original=fog?fog.profile:null;
        var ground=GroundFogVolume.CurrentLook;
        var old=(RenderSettings.skybox,RenderSettings.fogColor,RenderSettings.fogDensity,RenderSettings.ambientSkyColor,RenderSettings.ambientEquatorColor,RenderSettings.ambientGroundColor);
        try{
            foreach(var r in hide)r.forceRenderingOff=true;
            foreach(var c in labels)c.enabled=false;
            Setup(width);
            Directory.CreateDirectory(folder);
            string active="";
            for(int i=first;i<=last;i+=step){
                var preset="Hazardous - Day";
                if(active!=preset){
                    active=preset;
                    var env=Asset<EnvironmentPreset>("_Data/Environments/"+preset+".asset");
                    RenderSettings.skybox=env.Skybox;RenderSettings.fogColor=env.fogColor;RenderSettings.fogDensity=env.fogDensity;
                    RenderSettings.ambientSkyColor=env.ambientLighting.skyColor;RenderSettings.ambientEquatorColor=env.ambientLighting.equatorColor;RenderSettings.ambientGroundColor=env.ambientLighting.groundColor;
                    if(fog){fog.profile=env.volumetricFogProfile;fog.UpdateMaterialPropertiesNow();}
                    GroundFogVolume.SetEnvironmentLook(env.groundFog.Resolve(env),true);
                }
                Shot(i/30f);
                foreach(var pair in skins)if(pair.Key.gameObject.activeInHierarchy){
                    pair.Key.BakeMesh(pair.Value);
                    pair.Value.RecalculateBounds();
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
            foreach(var a in new[]{l,w,s,g})if(a!=null&&a.graph.IsValid())a.graph.Destroy();
            if(stage)Object.DestroyImmediate(stage);
            if(rt)Object.DestroyImmediate(rt);
            if(read)Object.DestroyImmediate(read);
            foreach(var obj in garbage)Object.DestroyImmediate(obj);
            (RenderSettings.skybox,RenderSettings.fogColor,RenderSettings.fogDensity,RenderSettings.ambientSkyColor,RenderSettings.ambientEquatorColor,RenderSettings.ambientGroundColor)=old;
            if(fog){fog.profile=original;fog.UpdateMaterialPropertiesNow();}
            GroundFogVolume.SetEnvironmentLook(ground,true);
        }
    }
}
