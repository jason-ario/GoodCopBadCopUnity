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
public class MimicTake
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
    Actor l,arms;
    Transform torch,torchGrip,red;
    V home;
    Light violet,spill,key;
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
        stage=new GameObject("Mimic • temporary shoot"){hideFlags=HideFlags.HideAndDontSave};
        stage.SetActive(false);
        cam=Node("Lens").AddComponent<Camera>();
        var source=Camera.main;
        cam.CopyFrom(source);cam.enabled=false;cam.nearClipPlane=.025f;
        cam.cullingMask|=1;
        var data=cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing=true;data.volumeLayerMask=source.GetUniversalAdditionalCameraData().volumeLayerMask;
        rt=new RenderTexture(width,width*16/9,24);read=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        cam.targetTexture=rt;cam.aspect=9f/16;cam.usePhysicalProperties=false;cam.ResetProjectionMatrix();
        l=new Actor(stage,"Game Systems/Player",new[]{"Breathing Idle.anim","Walking.anim"});
        arms=new Actor(stage,"Game Systems/Player",new[]{"Holding Flashlight.anim","Holding ID Card.anim"},false,true);
        var mounts=arms.root.GetComponentsInChildren<Transform>(true);
        torchGrip=mounts.First(o=>o.name=="Flashlight (1)");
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
        var warm=Node("Desk practical").AddComponent<Light>();
        warm.transform.position=new V(1.9f,3.08f,-12.37f);warm.range=3.3f;warm.color=new Color(1,.72f,.44f);warm.intensity=1.5f;
        var rim=Node("Amber interior").AddComponent<Light>();
        rim.transform.position=new V(.68f,2.5f,-13.62f);rim.range=3.35f;rim.color=new Color(1,.57f,.28f);rim.intensity=1.7f;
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
            var handle=Node("Stamp"); red=handle.transform;
            handle.transform.SetPositionAndRotation(art.transform.position,art.transform.rotation);
            handle.transform.localScale=art.transform.lossyScale;
            handle.AddComponent<MeshFilter>().sharedMesh=art.GetComponent<MeshFilter>().sharedMesh;
            handle.AddComponent<MeshRenderer>().sharedMaterial=Asset<Material>("_Models/ink-pad-and-rubber-stamp/source/"+new[]{"Green stampl 2","Yellow Stamp","Red Stamp"}[j++]+".mat");
        }
        home=red.position;
        foreach(var r in stage.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            info+=r.name+" "+string.Join(",",r.sharedMaterials.Select(m=>m.name))+";";
        info+=red.GetComponent<Renderer>().bounds.ToString();
        foreach(var x in new[]{7.32f,9.96f,12.72f}){
            var fill=Node("Lane practical").AddComponent<Light>();
            fill.transform.position=new V(x-1.32f,2.86f,-8.51f);fill.range=2.95f;fill.intensity=1.4f;
        }
        var lamp=Node("Counter bounce").AddComponent<Light>();lamp.color=new Color(1,.81f,.61f);
        lamp.transform.position=new V(1.89f,1.91f,-10.85f);lamp.range=1.85f;lamp.intensity=.36f;
        key=Node("Queue fill").AddComponent<Light>();key.range=4;key.color=new Color(.83f,.92f,1);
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
        // Giorgi's UV island is rotated 45 degrees. Landmarks use the same
        // 256-square top-left coordinates as ReplacementFace.GetLayout.
        var head=skins.Keys.First(o=>o.transform.IsChildOf(l.root)&&o.sharedMaterials.Any(m=>m.name=="head"));
        var face=head.transform.Find("Surface").GetComponent<MeshRenderer>();
        var faceSkinMats=face.sharedMaterials;
        int index=Array.FindIndex(head.sharedMaterials,m=>m.name=="head");
        var faceSkin=new Material(faceSkinMats[index]); garbage.Add(faceSkin);
        var albedo=faceSkin.mainTexture;
        var paint=new Material(Resources.Load<Shader>("ReplacementFace"));garbage.Add(paint);
        paint.SetVector("_Eyes",new Vector4(197,183,225,211));
        paint.SetVector("_Mouth",new Vector4(194,214,0,0));
        paint.SetFloat("_Stage",0);
        paint.SetFloat("_Grin",.89f);
        var result=new RenderTexture(albedo.width,albedo.height,0){
            name="Giorgi Replaced",useMipMap=true,wrapMode=albedo.wrapMode
        };
        garbage.Add(result);
        var active=RenderTexture.active;
        Graphics.Blit(albedo,result,paint);
        RenderTexture.active=result;
        var copyFace=new Texture2D(albedo.width,albedo.height,TextureFormat.RGB24,false);
        garbage.Add(copyFace);
        copyFace.ReadPixels(new Rect(0,0,albedo.width,albedo.height),0,0,false);
        File.WriteAllBytes("Shorts/Mimic/Giorgi-Replaced.png",copyFace.EncodeToPNG());
        RenderTexture.active=active;
        faceSkin.mainTexture=result;
        faceSkinMats[index]=faceSkin;
        face.sharedMaterials=faceSkinMats;
    }
    // Camera offsets are relative to the face, looking toward the yard at positive Z.
    void Frame(V aim,V offset,float fov,float roll=0){
        cam.transform.position=aim+offset;
        cam.transform.LookAt(aim);cam.transform.Rotate(0,0,roll);
        cam.fieldOfView=fov;
    }
    static readonly V mark=new V(1.82f,-.11f,-9.22f);
    // Local axes are across the knuckles, palm normal and finger direction.
    void Fingers(Actor a,bool right,V up,V across,float curl,float split=0,float point=0){
        var hand=a.Bone(right?B.RightHand:B.LeftHand);
        var first=right?B.RightIndexProximal:B.LeftIndexProximal;
        Transform J(int i)=>a.Bone(first+i);
        var basis=Quaternion.LookRotation(up,across);
        hand.rotation=basis*Quaternion.Inverse(Quaternion.LookRotation(J(3).position-hand.position,J(0).position-J(9).position))*hand.rotation;
        V palm=basis*(right?V.left:V.right);
        for(int i=0;i<4;i++){
            float f=i==0?curl*(1-split)*(1-point):i==1?curl*(1-split):curl;
            var axis=V.Cross(up,palm).normalized;
            var ray=(up+across*((1.5f-i)*.098f+split*(i==0?.14f:-.13f))*(1-f)).normalized;
            for(int k=0;k<2;k++){
                var b=J(i*3+k);
                b.rotation=Quaternion.FromToRotation(J(i*3+k+1).position-b.position,Quaternion.AngleAxis(f*(k==0?75:164),axis)*ray)*b.rotation;
            }
            J(i*3+2).rotation=Quaternion.AngleAxis(55*f,axis)*J(i*3+2).rotation;
        }
        var thumb=a.Bone(right?B.RightThumbProximal:B.LeftThumbProximal);
        var joint=a.Bone(right?B.RightThumbIntermediate:B.LeftThumbIntermediate);
        thumb.rotation=Quaternion.FromToRotation(joint.position-thumb.position,up*.45f+across*(.75f-.7f*curl)+palm*(.3f+curl*.55f))*thumb.rotation;
    }
    void Shot(float t){
        float H(float a,float b,float c,float d)=>Beat(t,a,b,c,d);
        float u=t-.51f+.40f*Ease(5,14,t)+.77f*Ease(14.4f,15.5f,t);
        float tilt(float x)=>Beat(x,3,3.59f,4.19f,4.87f)-.6f*Beat(x,4.68f,5.06f,5.3f,5.7f)-Beat(x,18.89f,19.67f,20.44f,21.26f);
        float desk=H(21,23.6f,25,27.6f),lift=H(24,25.43f,26.4f,27.85f);
        float beam=H(9,9.76f,11.17f,11.94f);
        float push=H(1.9f,6,8.5f,10)+H(14.4f,18,20,22)+H(26,28,28.5f,30);
        float sway=Sin(t*PI/3);
        l.Pose(mark,180,.8f+.54f*sway);
        float down=Beat(u,21.4f,22.2f,24.6f,25.3f);
        l.Turn(B.Spine,4*push,2*sway,5*tilt(u));
        l.Turn(B.Chest,3*down,-5*down,4*tilt(u));
        l.Turn(B.Head,4+21*down,-9*down-2*sway,24*tilt(u));
        var eye=new V(1.82f+.05f*sway,2.46f+.018f*Sin(2*PI*t/3),-12.32f+.15f*push-.53f*desk);
        var aim=new V(1.82f+.14f*desk,2.07f+.075f*push-.41f*desk,-9.22f);
        Frame(aim,eye-aim,33-2.7f*push+11*desk,14*tilt(t)+.6f*sway);
        key.transform.position=new V(1.31f,2.9f,-10.24f);key.intensity=.23f;
        arms.root.localScale=V.one*.53f;
        arms.Pose(eye-cam.transform.forward*1.5f,0,.1f);
        var q=cam.transform.rotation;
        V Screen(float x,float y,float depth)=>cam.ViewportToWorldPoint(new V(x,y,depth));
        void Place(bool right,V pos){
            var h=arms.Bone(right?B.RightHand:B.LeftHand);
            var e=arms.Bone(right?B.RightLowerArm:B.LeftLowerArm);
            var a=arms.Bone(right?B.RightUpperArm:B.LeftUpperArm);
            var rot=h.rotation;
            a.rotation=Quaternion.FromToRotation(e.position-a.position,q*V.forward)*a.rotation;
            e.rotation=Quaternion.FromToRotation(h.position-e.position,q*new V(right?-1.04f:.56f,.73f,1))*e.rotation;
            h.rotation=rot;
            a.position+=pos-h.position;
        }
        foreach(bool visitor in new[]{true,false}){
            float x=visitor?u:t;
            float F(float a,float b,float c,float d)=>Beat(x,a,b,c,d);
            float wave=visitor ? F(-.4f,.2f,2.09f,2.8f)+F(28.22f,28.82f,29.6f,30.48f)
                               : (1-Ease(2.09f,2.8f,x))+Ease(28.22f,28.82f,x);
            float scratch=F(5.87f,6.42f,7,7.48f),nose=F(7.04f,7.51f,8.15f,8.64f);
            float test=F(11.92f,12.46f,17.84f,18.55f);
            float two=F(16.37f,16.65f,17.74f,18.18f);
            float fist=F(12.57f,12.76f,12.94f,13.15f)+F(13.22f,13.41f,13.59f,13.8f)+F(13.87f,14.06f,14.31f,14.58f)+F(15,15.39f,18,18.4f);
            float wag=wave*Sin(10*PI*x/3);
            float raised=wave+test;
            if(visitor){
                var h=l.Head;
                var target=h+new V(-.237f+.017f*wag,-.93f+.76f*raised,-.21f-.17f*raised);
                target=V.Lerp(target,h+new V(-.28f,.015f+.023f*Sin(18*x),-.10f),scratch);
                target=V.Lerp(target,h+new V(-.222f,-.248f,-.195f),nose);
                l.Reach(true,target,1);
                var rot=Quaternion.Euler(-156+148*raised+156*Clamp01(scratch+nose),0,-18*wag-32*scratch-39*nose);
                Fingers(l,true,rot*V.up,rot*V.right,fist+.85f*(scratch+nose)+.52f*(1-raised-scratch-nose),two,scratch+nose);
                float other=F(9,9.76f,11.17f,11.94f),take=F(21.96f,23.78f,26.9f,27.78f);
                l.Reach(false,h+new V(.255f,-.93f+.67f*other+.44f*take+.28f*Beat(x,24,25.43f,26.4f,27.85f),-.21f-.18f*other-.30f*take),1);
                var r=Quaternion.Euler(-155+155*other+105*take,-75*other,12);
                Fingers(l,false,r*V.up,r*V.left,.46f*(1-other-take)+.79f*other+F(23.94f,24.4f,26.93f,27.5f));
            }else{
                var rot=q*Quaternion.Euler(9,0,-19*wag-28*scratch-49*nose);
                Fingers(arms,false,rot*V.up,rot*V.right,fist+.74f*(scratch+nose),two,scratch+nose);
                Place(false,Screen(.26f+.035f*wag-.18f*scratch-.17f*nose,-.65f+.93f*raised+1.15f*scratch+.975f*nose+.026f*scratch*Sin(18*x),1.18f));
            }
        }
        arms.root.GetComponentInChildren<SkinnedMeshRenderer>().transform.Find("Surface").GetComponent<MeshRenderer>().enabled=(t<2.81f||t>5.85f&&t<8.65f||beam>0||t>11.9f&&t<18.56f||t>21.91f);
        torch.gameObject.SetActive(beam>0);
        violet.enabled=spill.enabled=beam>.6f;
        arms.Bone(B.RightHand).localScale=V.one;
        if(beam>0){
            var pivot=Screen(.76f,.22f-.63f*(1-beam),1.35f);
            var focus=l.Head+new V(.23f*Sin(t*5),-.19f,0);
            var rot=Quaternion.LookRotation(focus-pivot)*Quaternion.Euler(-10,-28,12);
            var hand=arms.Bone(B.RightHand);
            hand.rotation=rot*Quaternion.Inverse(torchGrip.rotation)*hand.rotation;
            Place(true,pivot+hand.position-torchGrip.position);
            var muzzle=torch.TransformPoint(0,.048f,.179f);
            violet.transform.SetPositionAndRotation(muzzle,Quaternion.LookRotation(focus-muzzle));
            spill.transform.position=muzzle;violet.intensity=2.35f;spill.intensity=.2f;
        }else{
            var reach=H(21.92f,23.76f,27.9f,28.64f);
            red.position=home+new V(-.158f,.565f,-.56f)*lift;
            var center=red.GetComponent<Renderer>().bounds.center;
            arms.Bone(B.RightHand).localScale=V.one*1.28f;
            Fingers(arms,true,new V(-.61f,.07f,.79f).normalized,V.up,.8f*H(23.74f,24.07f,27.72f,27.99f));
            Place(true,V.Lerp(Screen(1.28f,-.44f,1),center+new V(.086f,.047f,-.101f),reach));
        }
    }
    static MainSceneLifetimeScope Scope(){
        if(!Application.isPlaying || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!="Main")
            throw new InvalidOperationException("Start a dedicated Main Play Mode session first.");
        return Object.FindAnyObjectByType<MainSceneLifetimeScope>();
    }
    public static string PrepareDay(){
        var scope=Scope();
        var service=scope.Container.Resolve<IEnvironmentService>();
        var model=scope.Container.Resolve<IEnvironmentModel>();
        service.SetPresetLocked(false);
        service.ApplyPreset(Asset<EnvironmentPreset>("_Data/Environments/Glacial Blue - Day.asset"));
        service.ApplyNightPreset(Asset<EnvironmentPreset>("_Data/Environments/Glacial Blue - Night.asset"));
        service.ForceSuspectProgress(0,1);
        service.SetPresetLocked(true);
        return model.CurrentPreset.CurrentValue.name+" dusk "+model.DayNightProgress.CurrentValue;
    }
    public static string Render(int width,int first,int last,int step,string folder){
        var model=Scope().Container.Resolve<IEnvironmentModel>();
        if(model.CurrentPreset.CurrentValue?.name!="Glacial Blue - Day"||model.DayNightProgress.CurrentValue>0)
            throw new InvalidOperationException("Call PrepareDay and allow the runtime lighting to settle first.");
        // A second camera in a bunker can have a local fog override. Refresh the
        // active outdoor preset through the runtime adapter for the checkpoint lens.
        Scope().Container.Resolve<IEnvironmentService>().ApplyPreset(model.CurrentPreset.CurrentValue);
        var take=new MimicTake();
        return take.Run(width,first,last,step,folder);
    }
    string Run(int width,int first,int last,int step,string folder){
        var xray=GameObject.Find("X ray machine");
        var snow=Object.FindAnyObjectByType<CheckpointWeather>().GetComponentsInChildren<ParticleSystem>().First(p=>p.name=="Snow");
        var hide=Object.FindObjectsByType<Renderer>().Where(r=>!r.forceRenderingOff &&
            (r.name=="Stamp" || r.GetComponentInParent<InkStamp>()!=null || r.name=="Normal Glass" && r.transform.parent?.name=="Breakable Glass" || r.name=="CrackOverlay" || r.gameObject==snow.gameObject || r.transform.parent?.name=="Inspection bay - works through day 6" ||
            r.transform.parent?.name=="Line035" && r.name=="Light" ||
            xray && r.transform.IsChildOf(xray.transform)||r.name.StartsWith("RollingShutter") && V.Distance(r.bounds.center,mark)<4)).ToArray();
        var asyncShaders=ShaderUtil.allowAsyncCompilation;
        var labels=Object.FindObjectsByType<Canvas>().Where(c=>c.name=="InkLabel"&&c.enabled).ToArray();
        var prev=RenderTexture.active;
        try{
            foreach(var r in hide)r.forceRenderingOff=true;
            foreach(var c in labels)c.enabled=false;
            Setup(width);
            // Keep this runtime emitter at the booth and advance it one video frame
            // at a time, independently of the gameplay camera and capture batch size.
            var flakes=Object.Instantiate(snow,stage.transform);
            flakes.GetComponent<ParticleSystemRenderer>().forceRenderingOff=false;
            flakes.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            flakes.transform.position=new V(mark.x,snow.transform.position.y,mark.z);
            var emission=flakes.emission;
            emission.rateOverTimeMultiplier*=2.4f;
            var particles=flakes.main;particles.maxParticles*=3;particles.startSizeMultiplier*=2.2f;
            flakes.useAutoRandomSeed=false;flakes.randomSeed=1704;
            flakes.Simulate(9+first/30f,true,true,true);
            Directory.CreateDirectory(folder);
            for(int i=first;i<=last;i+=step){
                if(i>first)flakes.Simulate(step/30f,true,false,true);
                Shot(i/30f);
                foreach(var pair in skins)if(pair.Key.gameObject.activeInHierarchy){
                    pair.Key.BakeMesh(pair.Value);
                    if(pair.Key.sharedMaterials.Any(m=>m.name=="head")&&pair.Key.transform.IsChildOf(l.root)&&i>=786){
                        // Lift the lip corners on the temporary baked face.
                        var surf=pair.Key.transform.Find("Surface");
                        var verts=pair.Value.vertices;
                        float grin=Beat(i/30f,26.2f,27.94f,29.2f,30);
                        for(int j=0;j<verts.Length;j++){
                            V p=surf.TransformPoint(verts[j]);
                            var d=p-l.Head;
                            float mouth=Ease(.064f,.12f,-d.z)*Exp(-Pow((d.y+.106f)/.052f,2)-Pow((Abs(d.x)-.048f)/.032f,2));
                            verts[j]=surf.InverseTransformPoint(p+grin*mouth*new V(.006f*Sign(d.x),.012f,0));
                        }
                        pair.Value.vertices=verts;
                    }
                    pair.Value.RecalculateBounds();
                    if(pair.Key.transform.IsChildOf(arms.root))
                        pair.Key.transform.Find("Surface").localScale=V.one/pair.Key.transform.lossyScale.x;
                }
                if(i==first){
                    info+=" head "+cam.WorldToScreenPoint(l.Head)+" "+l.Head+" wrist "+arms.Hand(true)+" finger "+arms.Bone(B.RightMiddleProximal).position;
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
            foreach(var a in new[]{l,arms})if(a!=null&&a.graph.IsValid())a.graph.Destroy();
            if(stage)Object.DestroyImmediate(stage);
            if(rt)Object.DestroyImmediate(rt);
            if(read)Object.DestroyImmediate(read);
            foreach(var obj in garbage)Object.DestroyImmediate(obj);
        }
    }
}
