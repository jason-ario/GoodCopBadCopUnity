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
using Unity.Cinemachine;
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
    NoiseSettings wobble;
    RenderTexture rt;
    Texture2D read;
    Actor l,arms;
    Transform torch,torchGrip,red,stampGrip;
    Light ghost;
    ParticleSystem sparks;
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
        wobble=AssetDatabase.LoadAssetAtPath<NoiseSettings>("Packages/com.unity.cinemachine/Presets/Noise/6D Wobble.asset");
        if(!wobble)throw new InvalidOperationException("Missing Cinemachine 6D Wobble");
        cam=Node("Lens").AddComponent<Camera>();
        var source=Camera.main;
        cam.CopyFrom(source);cam.enabled=false;cam.nearClipPlane=.025f;
        cam.cullingMask|=1;
        var data=cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing=true;data.volumeLayerMask=source.GetUniversalAdditionalCameraData().volumeLayerMask;
        rt=new RenderTexture(width,width*16/9,24);read=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        cam.targetTexture=rt;cam.aspect=9f/16;cam.usePhysicalProperties=false;cam.ResetProjectionMatrix();
        l=new Actor(stage,"Game Systems/Player",new[]{"Breathing Idle.anim","Walking.anim"});
        arms=new Actor(stage,"Game Systems/Player",new[]{"Holding Flashlight.anim","Holding Stamp.anim"},false,true);
        var mounts=arms.root.GetComponentsInChildren<Transform>(true);
        stampGrip=mounts.First(o=>o.name=="Stamp_Green");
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
        ghost=Node("Echo light").AddComponent<Light>();ghost.range=1.7f;ghost.color=new Color(.38f,.47f,1);
        sparks=Node("Echo flare").AddComponent<ParticleSystem>();
        sparks.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
        var glow=sparks.GetComponent<ParticleSystemRenderer>();
        var mat=new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit"));garbage.Add(mat);
        var flareTex=new Texture2D(128,128,TextureFormat.RGBA32,false);garbage.Add(flareTex);
        for(int y=0;y<128;y++)for(int x=0;x<128;x++){
            float d=new Vector2(x-63.5f,y-63.5f).magnitude/64;
            float k=Exp(-7*d*d);
            flareTex.SetPixel(x,y,new Color(.28f+.72f*k,.49f+.51f*k,1,Clamp01(1.8f*k+.28f*Exp(-2*d*d)*(1-d))));
        }
        flareTex.Apply();mat.mainTexture=flareTex;
        mat.SetFloat("_Surface",1);mat.SetFloat("_ZWrite",0);mat.SetFloat("_SrcBlend",5);mat.SetFloat("_DstBlend",1);
        mat.renderQueue=3100;mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        glow.sharedMaterial=mat;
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
        File.WriteAllBytes("Shorts/MimicV4/Giorgi-Replaced.png",copyFace.EncodeToPNG());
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
    // Reflect the palm frame across the glass. Matching two axes preserves
    // the thumb side without assuming left and right bone rotations match.
    void MirrorStamp(float weight){
        if(weight<=0)return;
        V Mirror(V v)=>new V(v.x,v.y,-v.z);
        Quaternion Palm(Actor actor,bool right){
            V Axis(B b)=>actor.Bone(b).position-actor.Hand(right);
            var fingers=Axis(right?B.RightMiddleProximal:B.LeftMiddleProximal);
            var across=Axis(right?B.RightIndexProximal:B.LeftIndexProximal)-
                       Axis(right?B.RightLittleProximal:B.LeftLittleProximal);
            return right?Quaternion.LookRotation(Mirror(fingers),Mirror(across)):
                         Quaternion.LookRotation(fingers,across);
        }
        var wrist=l.Bone(B.LeftHand);
        var match=Palm(arms,true)*Quaternion.Inverse(Palm(l,false));
        wrist.rotation=Quaternion.Slerp(Quaternion.identity,match,weight)*wrist.rotation;
    }
    // Resolve the hands first so the lens moves independently of the wrists.
    // Crossfade the profile into its next cycle across the final second.
    void Handheld(float t){
        float fade=Ease(29,30,t);
        V Sample(NoiseSettings.TransformNoiseParams[] channels,V offset){
            V At(float time)=>NoiseSettings.GetCombinedFilterResults(channels,time*.15f,offset);
            return V.Lerp(At(t),At(t-30),fade);
        }
        float settle=Beat(t,11.1f,11.85f,14.45f,15.1f)+Beat(t,20,21,24.9f,25.55f);
        float gain=.24f*(1-.45f*settle);
        var shift=Sample(wobble.PositionNoise,new V(38,61,85));
        var angles=Sample(wobble.OrientationNoise,new V(94,37,15));
        cam.transform.Translate(shift*(gain*.36f),Space.Self);
        cam.transform.localRotation*=Quaternion.Euler(angles*gain);
    }
    void Shot(float t){
        float H(float a,float b,float c,float d)=>Beat(t,a,b,c,d);
        // One frame behind, then a deliberate lead only after the count.
        float u=t-(1-Ease(9,12,t))/30f+.37f*Beat(t,13.25f,13.85f,17.6f,18.6f)+.19f*H(19,20,26,27.6f);
        float tilt(float x)=>Beat(x,2.12f,2.34f,2.45f,2.68f)-Beat(x,2.47f,2.72f,2.85f,3.1f)
            -.52f*Beat(x,8.75f,9.17f,9.5f,9.94f)+.81f*Beat(x,17,17.4f,17.71f,18.17f)-.5f*Beat(x,26.55f,26.96f,27.3f,27.83f);
        float desk=H(19.48f,20.64f,22,23.5f)+.48f*H(23.5f,24.32f,25.16f,25.86f);
        float Lift(float x)=>Beat(x,21.74f,22.48f,26.35f,27.1f)-.12f*Beat(x,23.55f,24.1f,24.39f,24.95f);
        float lift=Lift(t), beam=H(5.13f,5.68f,7.34f,7.93f);
        float glow=H(7.73f,8.05f,10.24f,10.69f)*(1-.65f*H(8.17f,8.26f,8.3f,8.39f));
        float push=H(.3f,1.78f,2,2.35f)+H(3,3.8f,4.49f,5.13f)+H(7.55f,9.21f,10.14f,10.99f)
                  +H(13.34f,14.56f,16,16.76f)+H(17.39f,18.18f,19.26f,19.98f)+H(27,28.44f,29.15f,30);
        float sway=Sin(t*2*PI/5);
        float down=Beat(u,19.28f,19.8f,21.58f,22.09f)+.66f*Beat(u,23.14f,23.67f,24.32f,25.08f);
        l.Pose(mark,180,.82f+.5f*sway);
        l.Turn(B.Spine,4*push+3*down,2*sway,5*tilt(u));
        l.Turn(B.Chest,4*down,-6*down,5*tilt(u));
        l.Turn(B.Head,4+23*down,-9*down-2*sway-14*H(7.83f,8.25f,8.82f,9.15f),24*tilt(u));
        var eye=new V(1.82f+.045f*sway+.09f*tilt(t),2.46f+.018f*Sin(2*PI*t/3),-12.32f+.17f*push-.53f*desk);
        var aim=new V(1.82f+.2f*desk+.08f*glow,2.07f+.085f*push-.41f*desk-.05f*lift,-9.22f);
        Frame(aim,eye-aim,33-2.45f*push+11*desk,9*tilt(t)+.45f*sway);
        key.transform.position=new V(1.31f,2.9f,-10.24f);key.intensity=.23f;
        arms.root.localScale=V.one*.53f;
        arms.Pose(eye-cam.transform.forward*1.5f,0,.1f,t>19?1:0,.1f);
        var q=cam.transform.rotation;
        V Screen(float x,float y,float depth)=>cam.ViewportToWorldPoint(new V(x,y,depth));
        void Place(bool right,V pos){
            var h=arms.Bone(right?B.RightHand:B.LeftHand);
            var e=arms.Bone(right?B.RightLowerArm:B.LeftLowerArm);
            var a=arms.Bone(right?B.RightUpperArm:B.LeftUpperArm);
            var rot=h.rotation;
            a.rotation=Quaternion.FromToRotation(e.position-a.position,q*new V(right?-1.7f:1.5f,1.3f,1))*a.rotation;
            e.rotation=Quaternion.FromToRotation(h.position-e.position,q*new V(right?-1.6f:.64f,right&&beam>0?-.24f:.64f,1))*e.rotation;
            h.rotation=rot;
            a.position+=pos-h.position;
        }
        foreach(bool visitor in new[]{true,false}){
            float x=visitor?u:t;
            float F(float a,float b,float c,float d)=>Beat(x,a,b,c,d);
            float wave=1-Ease(1.65f,2.14f,x)+Ease(25.05f,25.55f,x);
            float scratch=F(3.06f,3.44f,3.57f,3.85f)+F(3.94f,4.22f,4.42f,4.86f);
            float nose=F(3.57f,3.85f,3.94f,4.22f);
            float test=F(10.8f,11.19f,18.74f,19.19f);
            float one=F(11.93f,12.13f,12.53f,12.69f)+F(16.55f,16.76f,17.52f,17.74f);
            float two=F(12.53f,12.69f,13.03f,13.21f)+F(13.89f,14.06f,15.76f,15.97f);
            float fist=F(11.47f,11.8f,17.68f,17.93f);
            float wag=wave*(1-F(27,27.4f,29.45f,30))*Sin(4*PI*x)*(.87f+.13f*Cos(2*PI*x));
            float stop=F(23.17f,23.71f,25.05f,25.55f);
            float raised=wave+test+stop;
            float close=F(27.06f,27.65f,29.07f,29.82f);
            fist+=.83f*close;
            one+=close;
            if(visitor){
                var h=l.Head;
                var target=h+new V(-.237f+.017f*wag+.055f*close+.16f*stop,-.93f+.76f*raised-.21f*stop,-.21f-.17f*raised-.18f*stop-.16f*close);
                target+=new V(-.28f,.024f+.013f*Sin(23*x),-.10f)*scratch+new V(-.222f,-.248f,-.195f)*nose
                        -(target-h)*(scratch+nose);
                l.Reach(true,target,1);
                var rot=Quaternion.Euler(-156+148*raised-41*close+156*(scratch+nose)-22*stop,0,-18*wag-32*close-32*scratch-39*nose-55*stop);
                Fingers(l,true,rot*V.up,rot*V.right,fist+.84f*(scratch+nose)+.42f*(1-raised-scratch-nose),two,scratch+nose+one);
                float other=F(5.13f,5.68f,10.32f,10.82f),take=F(20,21.27f,27.16f,27.58f);
                float open=F(7.49f,7.86f,10.32f,10.82f);
                float check=F(18.1f,18.51f,18.74f,19.19f);
                float sweep=Sin((x-5.7f)*4)*other;
                l.Reach(false,h+new V(.244f+.033f*sweep+.026f*open-.131f*Lift(x)+.073f*take,-.93f+.79f*other-.11f*open+.44f*take+.26f*Lift(x)+.76f*check,-.21f-.18f*other-.31f*take-.16f*check),1);
                var r=Quaternion.Euler(-155+155*(other+check)+102*take,-75*(other-open),12*other-13*sweep+9*take);
                r=Quaternion.AngleAxis(134*Max(0,other-open),V.forward)*r;
                Fingers(l,false,r*V.up,r*V.left,.46f*(1-other-take-check)+.94f*Max(0,other-open)+.78f*F(21.24f,21.54f,27.09f,27.25f));
            }else{
                var rot=q*Quaternion.Euler(9+19*close,0,-19*wag-28*close-28*scratch-49*nose-62*stop);
                Fingers(arms,false,rot*V.up,rot*V.right,fist+.74f*(scratch+nose),two,scratch+nose+one);
                Place(false,Screen(.26f+.035f*wag+.04f*close-.18f*scratch-.17f*nose+.163f*stop,-.65f+.93f*raised+1.15f*scratch+.975f*nose+.014f*stop,1.18f));
            }
        }
        var origin=l.Hand(false)*.26f+l.Bone(B.LeftMiddleProximal).position*.74f+V.back*.038f;
        ghost.transform.position=origin+V.back*.11f;ghost.intensity=glow*.17f;
        sparks.transform.position=origin;sparks.Clear();
        if(glow>0){
            var p=new ParticleSystem.Particle{position=V.zero,startSize=.22f*glow,startColor=Color.white,remainingLifetime=1,startLifetime=1};
            sparks.SetParticles(new[]{p},1);
        }
        torch.gameObject.SetActive(beam>0);
        violet.enabled=spill.enabled=beam>.6f;
        var hand=arms.Bone(B.RightHand);
        hand.localScale=V.one;
        if(beam>0){
            torch.localPosition=V.zero;torch.localRotation=Quaternion.identity;
            var pivot=Screen(.735f+.059f*Sin((t-5.7f)*4),.22f-.68f*(1-beam),1.35f);
            var focus=l.Head+new V(.24f*Sin((t-5.7f)*4),-.15f,0);
            var rot=Quaternion.LookRotation(focus-pivot)*Quaternion.Euler(-10,-25,8);
            hand.rotation=rot*Quaternion.Inverse(torchGrip.rotation)*hand.rotation;
            var bar= torch.TransformPoint(0,.149f,.018f);
            var around=Quaternion.AngleAxis(-48,torch.forward);
            var gripPos=pivot+bar-torchGrip.position+around*(hand.position-bar+torch.up*.013f);
            hand.rotation=around*hand.rotation;
            Place(true,gripPos);
            torch.SetPositionAndRotation(pivot,rot);
            var muzzle=torch.TransformPoint(0,.048f,.179f);
            violet.transform.SetPositionAndRotation(muzzle,Quaternion.LookRotation(focus-muzzle));
            spill.transform.position=muzzle;violet.intensity=2.4f;spill.intensity=.15f;
        }else if(t>19.4f){
            var reach=H(20,21.27f,27.16f,27.58f);
            red.position=home+new V(-.238f,.61f,-.31f)*lift;
            hand.localScale=V.one*1.27f;
            hand.rotation=Quaternion.Euler(0,148,0)*red.rotation*Quaternion.Inverse(stampGrip.rotation)*hand.rotation;
            MirrorStamp(Beat(u,20,21.15f,27.16f,27.58f));
            var handle=red.GetComponent<Renderer>().bounds.center+new V(.003f,-.008f,-.03f);
            var offset=stampGrip.TransformPoint(0,0,.0236f)-hand.position;
            float grasp=H(21.24f,21.54f,27.09f,27.25f);
            // Open the authored grip before the handle enters the palm.
            for(int n=0;n<4;n++){
                B first=B.RightIndexProximal+3*n;
                var ray=(arms.Bone(first).position-hand.position).normalized;
                for(int j=0;j<2;j++){
                    var joint=arms.Bone(first+j);
                    var next=arms.Bone(first+j+1);
                    joint.rotation=Quaternion.Slerp(Quaternion.identity,
                        Quaternion.FromToRotation(next.position-joint.position,ray),1-grasp)*joint.rotation;
                }
            }
            Place(true,V.Lerp(Screen(1.38f,-.59f,1),handle-offset+new V(.034f,0,-.021f)*(1-grasp),reach));
        }else{
            float check=H(18.1f,18.51f,18.74f,19.19f);
            Fingers(arms,true,q*V.up,q*V.left,0);
            Place(true,Screen(.74f,-.65f+.93f*check,1.18f));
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
    public static string OfflineRender(int width,int first,int last,int step,string folder){
        if(!Application.isPlaying||!QuickPlaySession.IsActive)
            throw new InvalidOperationException("Start a dedicated offline session.");
        var model=Scope().Container.Resolve<IEnvironmentModel>();
        if(model.CurrentPreset.CurrentValue?.name!="Glacial Blue - Day"||model.DayNightProgress.CurrentValue>0)
            throw new InvalidOperationException("Run PrepareDay first.");
        Scope().Container.Resolve<IEnvironmentService>().ApplyPreset(model.CurrentPreset.CurrentValue);
        var take=new MimicTake();
        using(var frames=take.Run(width,first,last,step,folder))
            while(frames.MoveNext()){}
        return take.info;
    }
    public static string Render(int width,int first,int last,int step,string folder){
        if(!Application.isPlaying||UnityEngine.SceneManagement.SceneManager.GetActiveScene().name!="Main")
            throw new InvalidOperationException("Requires Main Play Mode.");
        var take=new MimicTake();
        var frames=take.Run(width,first,last,step,folder);
        if(last-first<60*step){
            using(frames)while(frames.MoveNext()){}
            return take.info;
        }
        void Tick(){
            try{
                if(Application.isPlaying && frames.MoveNext())return;
            }catch(Exception ex){File.WriteAllText(Path.Combine(folder,"failure.txt"),ex.ToString());}
            EditorApplication.update-=Tick;
            frames.Dispose();
        }
        EditorApplication.update+=Tick;
        return "Scheduled capture";
    }
    IEnumerator<int> Run(int width,int first,int last,int step,string folder){
        var xray=GameObject.Find("X ray machine");
        var snow=Object.FindAnyObjectByType<CheckpointWeather>().GetComponentsInChildren<ParticleSystem>().First(p=>p.name=="Snow");
        var hide=Object.FindObjectsByType<Renderer>().Where(r=>!r.forceRenderingOff &&
            (r.name=="Stamp" || r.GetComponentInParent<InkStamp>()!=null || r.name=="Normal Glass" && r.transform.parent?.name=="Breakable Glass" || r.name=="CrackOverlay" || r.gameObject==snow.gameObject || r.transform.parent?.name=="Inspection bay - works through day 6" ||
            r.transform.parent?.name=="Line035" && r.name=="Light" ||
            xray && r.transform.IsChildOf(xray.transform)||r.name.StartsWith("RollingShutter") && V.Distance(r.bounds.center,mark)<4)).ToArray();
        var day=Asset<EnvironmentPreset>("_Data/Environments/Glacial Blue - Day.asset");
        var labels=Object.FindObjectsByType<Canvas>().Where(c=>c.name=="InkLabel"&&c.enabled).ToArray();

        try{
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
            flakes.Simulate(9+first/30f,true,true,true);flakes.Pause(true);
            Directory.CreateDirectory(folder);
            var visible=stage.GetComponentsInChildren<Renderer>(true).Where(r=>!r.forceRenderingOff).ToArray();
            var lights=stage.GetComponentsInChildren<Light>(true);
            var power=lights.Select(o=>o.intensity).ToArray();
            for(int i=first;i<=last;i+=step){
                var prev=RenderTexture.active;
                var sky=RenderSettings.ambientSkyColor;
                var horizon=RenderSettings.ambientEquatorColor;
                var ground=RenderSettings.ambientGroundColor;
                var fog=RenderSettings.fogColor;
                var masks=hide.Where(r=>r&&!r.forceRenderingOff).ToArray();
                var ui=labels.Where(c=>c&&c.enabled).ToArray();
                try{
                RenderSettings.ambientSkyColor=day.ambientLighting.skyColor;
                RenderSettings.ambientEquatorColor=day.ambientLighting.equatorColor;
                RenderSettings.ambientGroundColor=day.ambientLighting.groundColor;
                RenderSettings.fogColor=day.fogColor;
                foreach(var r in masks)r.forceRenderingOff=true;
                foreach(var c in ui)c.enabled=false;
                foreach(var r in visible)r.forceRenderingOff=false;
                for(int k=0;k<lights.Length;k++)lights[k].intensity=power[k];
                if(i>first){flakes.Simulate(step/30f,true,false,true);flakes.Pause(true);}
                Shot(i/30f);
                Handheld(i/30f);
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
                cam.Render();RenderTexture.active=rt;
                read.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);
                File.WriteAllBytes(Path.Combine(folder,i.ToString("D4")+".jpg"),read.EncodeToJPG(96));
                }finally{
                    RenderTexture.active=prev;
                    RenderSettings.ambientSkyColor=sky;
                    RenderSettings.ambientEquatorColor=horizon;
                    RenderSettings.ambientGroundColor=ground;
                    RenderSettings.fogColor=fog;
                    foreach(var r in masks)if(r)r.forceRenderingOff=false;
                    foreach(var c in ui)if(c)c.enabled=true;
                    foreach(var r in visible)if(r)r.forceRenderingOff=true;
                    foreach(var lamp in lights)if(lamp)lamp.intensity=0;
                }
                if(last-first>=60*step)yield return i;
            }
        }finally{
            foreach(var a in new[]{l,arms})if(a!=null&&a.graph.IsValid())a.graph.Destroy();
            if(stage)Object.DestroyImmediate(stage);
            if(rt)Object.DestroyImmediate(rt);
            if(read)Object.DestroyImmediate(read);
            foreach(var obj in garbage)Object.DestroyImmediate(obj);
        }
    }
}
