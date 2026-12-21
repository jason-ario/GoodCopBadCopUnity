using GoodCopBadCop.EnvironmentSystem;
using UnityEngine.Playables;
using UnityEngine.Animations;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;

using UnityEngine.Rendering.Universal;
using V=UnityEngine.Vector3;
using static UnityEngine.Mathf;
using Object=UnityEngine.Object;
using Random=UnityEngine.Random;

public static class Breach {
 const string dest="/private/tmp/breach/", assets="Assets/_GoodCopBadCop/";
 static Camera cam;

 static Texture2D pixels;
 static RenderTexture rt;
 static string log="";
 static void Call(object o,string name)=>o.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.Invoke(o,null);
 static Transform inactive;
 static void Visual(GameObject obj){
 GoodCopBadCop.FilmStudio.StudioStripper.Strip(obj,false);
 obj.transform.SetParent(null,true);obj.SetActive(true);}
 class Person {
 public GameObject human,mutant;
  public GameObject root;
  readonly System.Collections.Generic.List<(SkinnedMeshRenderer r,Mesh mesh)> skins=new();
  public Animator rig;
  public Transform head=>rig.GetBoneTransform(HumanBodyBones.Head);
  public Person(string id, Vector3 pos){
   var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(assets+"_Prefabs/"+(id=="giorgi_1"?"Game Systems/Player.prefab":id=="gambler"?"Characters/NPCs/Suspect Gambler.prefab":"Characters/"+id+".prefab"));
   root=Object.Instantiate(prefab,inactive);
 if(id.Contains("Irina")){
 var config=new SerializedObject(root.GetComponent<SuspectCharacter>());
 human=(GameObject)config.FindProperty("_baseVersion").objectReferenceValue;
 mutant=(GameObject)config.FindProperty("_mutatedVersion").objectReferenceValue;
 }
   if(id=="giorgi_1"){
    var appearance=new SerializedObject(root.GetComponent<PlayerAppearanceController>());
    foreach(var group in new[]{"_player1Objects","_player2Objects"}){
     var list=appearance.FindProperty(group);
     for(int j=0;j<list.arraySize;j++){
      var obj=(GameObject)list.GetArrayElementAtIndex(j).objectReferenceValue;

      obj.SetActive(group=="_player1Objects");
     }
    }
    var hats=new SerializedObject(root.GetComponent<PlayerHatController>());
    var choices=hats.FindProperty("hats");
    for(int j=0;j<choices.arraySize;j++)((GameObject)choices.GetArrayElementAtIndex(j).objectReferenceValue).SetActive(j==hats.FindProperty("_defaultHatIndex").intValue);
    var model=root.GetComponentsInChildren<Transform>(true).First(t=>t.name=="Giorgi 1");
    for(var tr=model;tr!=root.transform;tr=tr.parent){tr.gameObject.SetActive(true);}
    foreach(Transform child in root.transform)if(!model.IsChildOf(child))child.gameObject.SetActive(false);
    foreach(var b in root.GetComponentsInChildren<Behaviour>())if(!(b is Animator))b.enabled=false;
    foreach(var r in root.GetComponentsInChildren<Renderer>()){
     r.enabled=r.name!="Radiation Mask" && r.transform.IsChildOf(model);

    }
   }
   if(id!="gambler")Visual(root);else root.transform.SetParent(null,true);
 root.transform.SetPositionAndRotation(pos,Quaternion.identity);
   rig=root.GetComponentsInChildren<Animator>().First();
   rig.cullingMode=AnimatorCullingMode.AlwaysAnimate;
   foreach(var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))r.updateWhenOffscreen=true;
   rig.runtimeAnimatorController=null;rig.Rebind();
   if(id=="giorgi_1"){

    head.localScale=Vector3.one;
    foreach(var r in root.GetComponentsInChildren<SkinnedMeshRenderer>().Where(r=>r.enabled)){
     var proxy=new GameObject("Sample");
     proxy.transform.SetParent(r.transform,false);
     var mesh=new Mesh();mesh.hideFlags=HideFlags.HideAndDontSave;
     proxy.AddComponent<MeshFilter>().sharedMesh=mesh;
     proxy.AddComponent<MeshRenderer>().sharedMaterials=r.sharedMaterials;
     skins.Add((r,mesh));meshes.Add(mesh);r.enabled=false;
    }
   }
  }
  public T Get<T>() where T:Anomaly=>root.GetComponentInChildren<T>(true);
  public void Pose(string clip,float time){
   var path=clip.StartsWith("@")? "_Animations/"+clip.Substring(1):clip.EndsWith(".anim")? "_Umotion Projects/Umotion Animations/"+clip : "_Animations/"+(clip.Contains("/")?clip:"Character Animations/"+clip)+".fbx";
   var c=AssetDatabase.LoadAllAssetsAtPath(assets+path).OfType<AnimationClip>().First(a=>!a.name.StartsWith("__preview"));
   var p=root.transform.position;var q=root.transform.rotation;
   if(rig.isHuman){
    var graph=PlayableGraph.Create("Take");
    try{
     graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
     var output=AnimationPlayableOutput.Create(graph,"Pose",rig);
     var sample=AnimationClipPlayable.Create(graph,c);
     sample.SetApplyFootIK(false);
     output.SetSourcePlayable(sample);
     graph.Play();sample.SetTime(time%c.length);graph.Evaluate(0);
    }finally{graph.Destroy();}
   }else c.SampleAnimation(rig.gameObject,time%c.length);
   if(root.name.StartsWith("Player")) head.localScale=Vector3.one;
   root.transform.SetPositionAndRotation(p,q);
   if(render)foreach(var pair in skins) {
    pair.r.BakeMesh(pair.mesh,true);pair.mesh.RecalculateBounds();

   }
  }
 }
 static Renderer[] hide=Array.Empty<Renderer>();
 static GameObject Prop(string path,V pos,float yaw=0){
 var o=Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(assets+"_Prefabs/"+path+".prefab"),inactive);Visual(o);
 o.transform.SetPositionAndRotation(pos,Quaternion.Euler(0,yaw,0));return o;}
 static void Look(EnvironmentPreset preset){
 var fog=Object.FindAnyObjectByType<VolumetricFogAndMist2.VolumetricFog>();
 var adapter=new EnvironmentRenderAdapter(null,fog,null);
 typeof(EnvironmentRenderAdapter).GetMethod("ApplyPreset",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(adapter,new object[]{preset,true});
 log+=" "+preset.name;
 }
 static void Shoot(){
 var schedule=AssetDatabase.LoadAssetAtPath<EnvironmentSchedule>(assets+"_Data/Environments/Environment Schedule.asset");
 Look(schedule.GetPresetForDay(1));
 inactive=new GameObject("Staging").transform;inactive.gameObject.SetActive(false);var up=V.up;var right=V.right;var f=V.forward;
 var key=new GameObject().AddComponent<Light>();key.type=LightType.Directional;key.intensity=.29f;key.transform.rotation=Quaternion.Euler(35,145,0);
 var fill=new GameObject().AddComponent<Light>();fill.range=7;fill.intensity=.47f;
 var all=Object.FindObjectsByType<Renderer>();var xr=GameObject.Find("X ray machine").transform;
 hide=all.Where(r=>(r.name.StartsWith("RollingShutter")||r.name.Contains("Tutorial Arrow")||r.name=="Normal Glass"||r.name=="CrackOverlay"||r.name=="DustParticles"||r.transform.IsChildOf(xr)||r.GetComponentInParent<PlayerAppearanceController>()!=null||r.GetComponentInParent<SuspectCharacter>()!=null)&&!r.forceRenderingOff).ToArray();foreach(var r in hide)r.forceRenderingOff=true;
 var p=new V(1.54f,0,-9.2f);
 var g=new Person("giorgi_1",p);var s=new Person("gambler",p);
 int frame=0;float t=0,u=0;
 void Shot(int n,Action sample){
 for(int i=0;i<n;i++,frame++){
 t=i/30f;u=i/(n-1f);render=true;
 if(proof&&i!=0&&i!=n/2&&i!=n-1&&frame!=241&&frame!=120&&frame!=27&&frame!=226&&frame!=87&&frame!=230&&frame!=234&&frame!=250&&frame!=276)continue;
 filename=frame.ToString("D4");sample();}}
 void View(V pos,V aim,float angle=60,float roll=0){
 cam.transform.SetPositionAndRotation(pos,Quaternion.LookRotation(aim-pos)*Quaternion.Euler(.28f*Sin(t*10),.27f*Sin(t*7),roll+.4f*Sin(t*6)));
 cam.fieldOfView=angle;fill.transform.position=pos+up*.36f;
 }
 void Snap(){
 cam.Render();RenderTexture.active=rt;pixels.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);RenderTexture.active=null;
 File.WriteAllBytes(dest+filename+".jpg",pixels.EncodeToJPG(95));}
 void Place(Person a,V at,float yaw,string clip,float time){a.root.transform.SetPositionAndRotation(at,Quaternion.Euler(0,yaw,0));a.Pose(clip,time);}
 float E(float a,float b)=>SmoothStep(0,1,(u-a)/(b-a));
 var eye=new V(1.6f,2.42f,-11.73f);
 var folder=Prop("Interactables/Documents/Folder",new V(1.77f,1.36f,-11.45f),90);
 var stamp=Prop("Equipment/Pickups/Stamp_Red",p);
 g.root.SetActive(false);
 var red=new Material(Shader.Find("Universal Render Pipeline/Unlit"));red.color=new Color(.61f,.013f,.018f);
 var ink=new GameObject("ink");var ring=ink.AddComponent<LineRenderer>();ring.sharedMaterial=red;ring.widthMultiplier=.009f;ring.loop=true;ring.positionCount=32;
 for(int k=0;k<32;k++)ring.SetPosition(k,new V(1.73f+.064f*Cos(k*PI/16),1.38f,-11.57f+.064f*Sin(k*PI/16)));
 for(int k=0;k<2;k++){
 var stroke=new GameObject().AddComponent<LineRenderer>();stroke.transform.parent=ink.transform;stroke.sharedMaterial=red;stroke.widthMultiplier=.015f;
 stroke.SetPosition(0,new V(1.7f,1.381f,-11.57f+(k==0?.03f:-.03f)));stroke.SetPosition(1,new V(1.76f,1.381f,-11.57f+(k==0?-.03f:.03f)));}
 var gold=new Material(red);gold.color=new Color(1,.82f,.33f);
 var glass=new Material(red);glass.color=new Color(.62f,.78f,.83f);
 var blood=new Material(red);blood.color=new Color(.34f,.004f,.01f);
 var debris=Enumerable.Range(0,85).Select(i=>{var a=GameObject.CreatePrimitive(PrimitiveType.Cube);a.SetActive(false);return a;}).ToArray();
 void Spray(V source,float age,Material mat,float speed,float scale,int n){
 for(int j=0;j<debris.Length;j++){
 var a=debris[j];float d=age-.004f*(j%11);a.SetActive(j<n&&d>=0&&d<.55f);if(!a.activeSelf)continue;
 a.GetComponent<Renderer>().sharedMaterial=mat;
 var v=new V(Sin(91*j),Cos(j*21)+.25f,-.32f-.6f*Abs(Sin(j*57)));
 a.transform.position=source+v*(.06f+speed*d)-up*7*d*d;
 a.transform.localScale=new V(.6f,.12f,1.6f)*scale*(.6f+.38f*Sin(j*45))*(1-d);
 a.transform.rotation=Quaternion.Euler(j*41+d*731,j*112+d*391,j*18);}}
 var flash=new GameObject().AddComponent<Light>();flash.color=new Color(1,.51f,.14f);flash.range=8;flash.enabled=false;
 var bolts=Enumerable.Range(0,12).Select(j=>{var b=new GameObject().AddComponent<LineRenderer>();b.sharedMaterial=gold;b.widthMultiplier=.013f;b.enabled=false;return b;}).ToArray();
 void Fire(V src,V end,bool on,int n){
 flash.enabled=on;flash.intensity=11;flash.transform.position=src;
 for(int j=0;j<bolts.Length;j++){var b=bolts[j];b.enabled=on&&j<n;
 b.SetPosition(0,src);b.SetPosition(1,j==0?end:src+new V(Sin(13*j)*.15f,Cos(17*j)*.13f,.36f*Sin(j*4)));}}
 Shot(23,()=>{Place(s,p,180,"Breathing Idle",t);
 ink.SetActive(u>.435f);stamp.transform.position=new V(1.73f,1.404f+.38f*(1-E(.1f,.45f)+E(.58f,1)),-11.57f);
 View(eye-f*.46f-up*(.08f+.045f*Sin(PI*u))+right*.12f,new V(1.73f,1.4f,-11.57f)+up*.28f*E(.72f,1),48);Snap();});
 ink.SetActive(false);stamp.SetActive(false);g.root.SetActive(true);
 var kill=new SerializedObject(KillMachineController.Instance);
 var source=(GameObject)kill.FindProperty("guns").objectReferenceValue;
 var machineGuns=Object.Instantiate(source,inactive);Visual(machineGuns);
 machineGuns.transform.SetPositionAndRotation(source.transform.position,source.transform.rotation);
 machineGuns.transform.localScale=source.transform.lossyScale;
 var tips=machineGuns.GetComponentsInChildren<ParticleSystem>();
 log+=" guns "+machineGuns.transform.position+" "+string.Join(",",tips.Take(8).Select(a=>a.name+a.transform.position));
 Shot(34,()=>{Place(g,new V(2.55f,0,-11.04f),-42-32*E(.4f,1),"Shocked",t+.12f);
 Place(s,p,180,"Falling Back Death",t*.89f);
 var target=s.head.position-up*.39f;
 int tick=frame-23;
 foreach(var fx in tips)fx.Simulate(.6f+t,false,true,false);
 Fire(tips[new[]{2,0,3,1}[(tick/3)%4]].transform.position,target,tick<22&&tick%3==1,8);
 Spray(target,tick<22?(tick%6)*.033f:t-.6f,blood,3,.07f,68);
 View(eye-right*.32f,p+up*(2.38f-.77f*u)+right*(.33f+.43f*E(.59f,1)),62,Sin(t*83)*.8f);Snap();});
 machineGuns.SetActive(false);g.root.SetActive(false);
 Fire(p,p,false,0);Spray(p,-1,blood,0,0,0);
 Look(schedule.GetPresetForDay(4));
 Place(s,p,180,"Breathing Idle",0);var worm=s.Get<SubdermalWormAnomaly>();int seed=1;
 for(;seed<5000;seed++){
 var rng=new System.Random(seed);
 if(rng.Next(1,6)!=5)continue;
 var pool=Enumerable.Range(0,13).ToList();int upper=0;
 for(int a=0;a<5;a++){int j=rng.Next(pool.Count);if(pool[j]<5)upper++;pool.RemoveAt(j);rng.Next();}
 if(upper>=4)break;
 }
 log+=" seed "+seed;
 worm.ActivateWithSeed(seed);
 for(int j=0;j<60;j++)Call(worm,"Tick");
 var machine=GameObject.Find("X ray machine");
 var control=Object.FindAnyObjectByType<XRayJoystickController>();
 var data=new SerializedObject(control);
 var monitor=(Transform)data.FindProperty("_monitorTransform").objectReferenceValue;
 var lens=((GameObject)data.FindProperty("_xRayCameraGO").objectReferenceValue).GetComponent<Unity.Cinemachine.CinemachineCamera>();
 var scanner=(XRayCamera)data.FindProperty("_xRayFeed").objectReferenceValue;
 var swivel=machine.GetComponent<XRaySwivelController>();
 var start=(V)control.GetType().GetField("_monitorStartLocalPos",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(control);
 var park=monitor.localPosition;var mode=scanner.ModeIndex;
 float Limit(string field)=>data.FindProperty(field).floatValue;
 var span=new V(Limit("_maxMoveX"),Limit("_maxMoveY"),0);
 var mid=start+up*Limit("_yOffset");
 foreach(var r in hide.Where(r=>r.transform.IsChildOf(machine.transform)))r.forceRenderingOff=false;
 try{
 scanner.SetMode(1);
 fill.transform.position=new V(1.74f,2.75f,-10.95f);cam.transform.SetPositionAndRotation(lens.transform.position,lens.transform.rotation);cam.fieldOfView=lens.Lens.FieldOfView;
 log+=" lens "+cam.transform.position+" "+cam.fieldOfView+" span "+span+" mid "+mid;
 Shot(42,()=>{
 Place(s,p,180,"Breathing Idle",t);Call(worm,"Tick");
 monitor.localPosition=mid+right*span.x*(-.68f*E(0,.47f)+.23f*E(.53f,.76f)-.12f*E(.82f,1))+up*span.y*(-.35f+1.35f*E(0,.48f)-.14f*E(.68f,.9f));
 Call(swivel,"LateUpdate");
 scanner.ForceRefresh();scanner.GetComponent<Camera>().Render();
 if(frame==78)log+=" monitor "+monitor.position+" scan "+scanner.transform.position+" worm "+scanner.ParasiteTargets.Count;
 Snap();});
 }finally{
 monitor.localPosition=park;Call(swivel,"LateUpdate");scanner.SetMode(mode);
 foreach(var r in hide.Where(r=>r.transform.IsChildOf(machine.transform)))r.forceRenderingOff=true;
 worm.InitializeDisabled();}
 key.color=new Color(1,.78f,.62f);fill.intensity=3.3f;fill.range=11;var yard=new V(-29,0,-49);
 var monsters=new[]{"Mutants/Mutant_Man Variant","Mutants/Mutant_Alexei","Mutants/Mutant_Man Variant"}.Select(id=>new Person(id,yard)).ToArray();
 var baked=new System.Collections.Generic.List<Action>();
 void PrepareSkin(Person actor){
 foreach(var skin in actor.root.GetComponentsInChildren<SkinnedMeshRenderer>().Where(z=>z.enabled)){
 var proxy=new GameObject("Pose");proxy.transform.SetParent(skin.transform,false);proxy.transform.localScale=V.one/skin.transform.lossyScale.x;
 var mesh=new Mesh();meshes.Add(mesh);proxy.AddComponent<MeshFilter>().sharedMesh=mesh;
 proxy.AddComponent<MeshRenderer>().sharedMaterials=skin.sharedMaterials;skin.enabled=false;
 baked.Add(()=>{skin.BakeMesh(mesh,false);mesh.RecalculateBounds();});}}
 foreach(var runner in monsters)PrepareSkin(runner);
 var gun=Prop("Equipment/Pickups/Shotgun",yard);
 Shot(56,()=>{var pos=yard+up*(2.12f+.06f*Sin(t*15))-f*u*4+right*u;
 for(int i=0;i<3;i++){
 bool down=i==1&&u>.39f;
 float clock=t*(i==1?1.3f:1.05f)+.29f*i;
 float stagger=i==2?E(.85f,.98f):0;
 var runner=monsters[i];
 Place(monsters[i],yard+right*((i-1)*(2.4f-u)+.21f*Sin(6*u+2*i))+f*(7-9*(down?Min(.39f,u):u)+Abs(i-1)*2.2f+.48f*(i-1)+stagger*.92f),180+(i-1)*14,down?"Falling Back Death":"@Character Animations/Running/T-Pose@Running.fbx",down?t-.715f:clock);
 if(!down){
 var spine=runner.rig.GetBoneTransform(HumanBodyBones.Spine);
 spine.rotation=Quaternion.Euler(-13+stagger*39,10*Sin(clock*9),7*Cos(clock*8))*spine.rotation;
 runner.head.rotation=Quaternion.Euler(8,0,8*Sin(clock*10))*runner.head.rotation;
 foreach(bool left in new[]{true,false}){
 float side=left?1:-1;
 var arm=runner.rig.GetBoneTransform(left?HumanBodyBones.LeftUpperArm:HumanBodyBones.RightUpperArm);
 var hand=runner.rig.GetBoneTransform(left?HumanBodyBones.LeftHand:HumanBodyBones.RightHand);
 float swing=Sin(clock*10)*side;
 var goal=arm.position+new V(.22f*side,-.33f+.32f*swing+.21f*u,-.62f-.25f*swing);
 Reach(runner,left,V.Lerp(hand.position,goal,.68f+.24f*u));
 }
 }}

 foreach(var bake in baked)bake();View(pos,yard+up*(1.96f-.68f*u)+f*4,68);
 fill.transform.position=pos+up*1.72f+f*2.85f-right*1.25f;
 float pump=E(.5f,.61f)-E(.64f,.76f);
 float kick=E(.38f,.44f)-E(.42f,.65f)+E(.85f,.91f)-E(.89f,1);
 cam.transform.Rotate(-7*kick,3*Sin(t*4)+14*E(.54f,.84f),3*kick);
 gun.transform.SetPositionAndRotation(cam.transform.TransformPoint(.23f+.02f*Sin(t*9),-.235f+.025f*Sin(t*13)-.045f*pump,.59f-.18f*kick-.055f*pump),cam.transform.rotation*Quaternion.Euler(-12*kick+3*pump,-8-4*pump,-7*kick-13*pump));
 V muzzle=gun.transform.position+gun.transform.forward*.81f;
 Fire(muzzle,muzzle+gun.transform.forward*.55f,frame==120||frame==121||frame==146||frame==147,12);
 if(u<.84f)Spray(yard+up*2.35f+f*3,t-.72f,blood,4,.1f,65);
 else Spray(monsters[2].head.position-up*.24f,t-1.56f,blood,3,.083f,49);Snap();});
 foreach(var m in monsters)m.root.SetActive(false);gun.SetActive(false);
 Fire(p,p,false,0);
 var barrier=all.Where(a=>a&&a.transform.parent&&a.transform.parent.name.StartsWith("Inspection bay - works")&&!a.forceRenderingOff).ToArray();
 hide=hide.Concat(barrier).ToArray();foreach(var a in barrier)a.forceRenderingOff=true;
 fill.intensity=.68f;fill.range=7;key.color=Color.white;var guards=new[]{new Person("NPCs/Suspect_Soldier",p),new Person("NPCs/Suspect_Soldier",p)};
 foreach(var a in guards){
 a.root.transform.localScale*=.97f;
 foreach(var b in a.root.GetComponentsInChildren<Renderer>())if(!(b is SkinnedMeshRenderer))b.enabled=false;
 }
 baked.Clear();
 foreach(var actor in guards.Append(s))PrepareSkin(actor);
 void Reach(Person a,bool left,V goal){
 Transform Bone(HumanBodyBones b)=>a.rig.GetBoneTransform(b);
 var arm=Bone(left?HumanBodyBones.LeftUpperArm:HumanBodyBones.RightUpperArm);
 var elbow=Bone(left?HumanBodyBones.LeftLowerArm:HumanBodyBones.RightLowerArm);
 var hand=Bone(left?HumanBodyBones.LeftHand:HumanBodyBones.RightHand);
 var dir=goal-arm.position;var l=(elbow.position-arm.position).magnitude;var m=(hand.position-elbow.position).magnitude;
 float dist=Clamp(dir.magnitude,Abs(l-m)+.001f,l+m-.001f);
 float along=(dist*dist+l*l-m*m)/(2*dist);
 var bend=V.ProjectOnPlane(frame>=207?right*(left?1:-1)+up*.27f+f*.34f:-up+f*.5f,dir).normalized;
 var offset=dir.normalized*along+bend*Sqrt(Max(0,l*l-along*along));
 arm.rotation=Quaternion.FromToRotation(elbow.position-arm.position,offset)*arm.rotation;
 elbow.rotation=Quaternion.FromToRotation(hand.position-elbow.position,goal-elbow.position)*elbow.rotation;}
 Shot(52,()=>{var at=p+right*(-.08f-.4f*u)+f*(.16f+1.05f*E(.13f,.43f)-.23f*E(.43f,.57f)+1.38f*E(.55f,.98f));
 Place(s,at,180,"@Restraining/Being Restrained.anim",t);
 float strain=Sin(u*PI);
 s.rig.GetBoneTransform(HumanBodyBones.Spine).Rotate(18*strain,24*Sin(12*u)*strain,12*Sin(8*u)*strain);
 for(int i=0;i<2;i++){
 int side=i==0?1:-1;
 var a=guards[i];
 Place(a,at+right*side*.76f+f*(.24f+.09f*Sin(11*u+i)),180+side*42,"Walking Backward (1)",t+i*.3f);
 a.rig.GetBoneTransform(HumanBodyBones.Spine).Rotate(-14*strain,0,side*8);
 var shoulder=s.rig.GetBoneTransform(i==0?HumanBodyBones.LeftUpperArm:HumanBodyBones.RightUpperArm);
 Reach(s,i==0,shoulder.position+right*side*.45f+f*.41f-up*(.25f+.18f*Sin(13*u+i)));
 Reach(a,i!=0,s.rig.GetBoneTransform(i==0?HumanBodyBones.LeftLowerArm:HumanBodyBones.RightLowerArm).position);
 Reach(a,i==0,s.rig.GetBoneTransform(i==0?HumanBodyBones.LeftHand:HumanBodyBones.RightHand).position);
 }
 foreach(var bake in baked)bake();View(eye+up*.12f,at+up*2.13f,56-10*u);Snap();});
 foreach(var a in guards)a.root.SetActive(false);s.root.SetActive(false);
 fill.intensity=.31f;var thermo=Prop("Equipment/Pickups/Forehead Thermometer",p);
 var display=thermo.GetComponentInChildren<TMPro.TMP_Text>(true);
 if(display){display.gameObject.SetActive(true);display.text="42.8";display.ForceMeshUpdate();}
 var beast=new Person("NPCs/Suspect_Irina Variant",p);

 var human=beast.human;var mutant=beast.mutant;
 var turned=mutant.GetComponentsInChildren<Animator>(true).First(a=>a.isHuman);


 human.SetActive(false);mutant.SetActive(true);beast.rig=turned;turned.cullingMode=AnimatorCullingMode.AlwaysAnimate;turned.runtimeAnimatorController=null;turned.Rebind();
 baked.Clear();PrepareSkin(beast);
 var window=Prop("Window Glass/Broken Glass",V.zero);
 var chunks=window.GetComponentsInChildren<MeshRenderer>();
 var bounds=chunks.First().bounds;
 foreach(var part in chunks)bounds.Encapsulate(part.bounds);
 log+=" glass "+chunks.Length+" "+bounds.size;
 var centerGlass=new V(1.82f,2.4f,-10.41f);
 var panes=chunks.Select(a=>(a,offset:a.bounds.center-bounds.center,rotation:a.transform.rotation,pivot:a.transform.position-a.bounds.center)).ToArray();
 window.SetActive(false);
 Transform B(HumanBodyBones bone)=>turned.GetBoneTransform(bone);
 Shot(56,()=>{
 float hit=E(.29f,.437f),wind=E(.16f,.3f)-hit;
 float pull=E(.47f,.72f),lunge=E(.805f,1),settle=E(.42f,.56f)-E(.57f,.78f);
 float lean=44*hit+17*pull-7*wind+8*settle;
 Place(beast,p-f*(.5f+.31f*hit+.53f*pull+.4f*lunge-.12f*wind),180,"Breathing Idle",t*.52f);
 var hips=B(HumanBodyBones.Hips);
 var neck=B(HumanBodyBones.Neck);
 var head=beast.head;
 var headRest=head.rotation;
 hips.rotation=Quaternion.Euler(-lean,9*wind-12*hit+23*pull-14*lunge,4*Sin(u*15))*hips.rotation;
 hips.position+=up*(1.86f-hips.position.y)*(hit*.45f+pull*.55f);
 neck.rotation=Quaternion.AngleAxis(lean*.56f,right)*neck.rotation;
 head.rotation=Quaternion.Euler(-6*wind-11*hit+7*pull,5*Sin(13*u),13*E(0,.24f)-24*hit+31*pull-17*lunge)*headRest;
 void Claw(bool left,V target,float weight){
 var hand=B(left?HumanBodyBones.LeftHand:HumanBodyBones.RightHand);
 var rest=hand.rotation;
 Reach(beast,left,V.Lerp(hand.position,target,weight));
 hand.rotation=Quaternion.AngleAxis((103-lean)*weight,right)*rest;
 }
 Claw(true,new V(2.29f,1.79f-.28f*E(.68f,.82f)+.28f*(E(.61f,.69f)-E(.69f,.79f))+.48f*(E(.24f,.365f)-E(.37f,.47f)),-10.51f-.72f*E(.64f,.79f)),E(.22f,.39f));
 Claw(false,new V(.91f,1.79f+.48f*(E(.41f,.53f)-E(.54f,.67f))+.32f*lunge,-10.57f-1.23f*lunge),E(.37f,.57f));
 foreach(var bake in baked)bake();
 float shock=E(.385f,.46f)-.72f*E(.46f,.68f);
 var gaze=V.Lerp(new V(1.54f,2.31f,-9.8f),head.position-up*.08f,E(.42f,.79f));
 View(eye-f*(.47f*pull+.43f*shock+.13f*lunge)-right*(.18f*shock+.1f*pull),gaze+up*(.17f*shock),56+12*hit,-12*shock+3*pull);
 cam.transform.Rotate(2*shock*Sin(t*47),3*shock*Sin(t*39),0);
window.SetActive(t>=.68f&&t<1.4f);
 if(window.activeSelf){
 int k=0;
 foreach(var part in panes){
 k++;
 var offset=part.offset;float d=Max(0,t-.68f-offset.magnitude*.035f);
 var turn=Quaternion.Euler(278*Sin(31*k)*d,400*Cos(13*k)*d,173*d);
 var velocity=offset*1.71f+new V(Sin(k*41),.5f+Cos(k*21),-1.35f-1.6f*Abs(Sin(k*35)));
 var tr=part.a.transform;
 tr.SetPositionAndRotation(centerGlass+offset+turn*part.pivot+velocity*d-up*6.7f*d*d,turn*part.rotation);
 }}
 Spray(new V(1.67f,2.26f,-10.41f),t-.69f,glass,4,.037f,42);
 display.text=u<.13f?"---":"42.8";
 thermo.transform.SetPositionAndRotation(cam.transform.TransformPoint(.19f-.044f*E(0,.23f),-.26f+.065f*E(0,.28f)-hit*.61f,.55f),cam.transform.rotation*Quaternion.Euler(0,-90,0));Snap();});
 window.SetActive(false);thermo.SetActive(false);beast.root.SetActive(false);g.root.SetActive(true);
 var power=new V(39,5.79f,-134);
 key.intensity=.08f;fill.intensity=.3f;
 var torch=new GameObject().AddComponent<Light>();torch.type=LightType.Spot;torch.spotAngle=48;torch.innerSpotAngle=20;torch.intensity=14;torch.range=15;
 Shot(42,()=>{Place(g,power-f*(3+u*3),180,"Walking",t);
 View(power-f*u*3+up*(2.4f+.055f*Sin(14*t))+right, power-f*7+up*2-right*1.6f*E(.3f,1),68);
 torch.transform.SetPositionAndRotation(cam.transform.position,cam.transform.rotation*Quaternion.Euler(6,27*Sin(4*u-1),0));Snap();});
 g.root.SetActive(false);
 torch.enabled=false;key.intensity=.29f;fill.range=24;fill.intensity=7;key.color=new Color(1,.58f,.43f);var fence=new V(-25.97f,0,-57.46f);
 var panel=Object.FindObjectsByType<PerimiterFence>().OrderBy(a=>V.Distance(a.transform.position,fence)).First();
 var meshesHere=panel.GetComponentsInChildren<Renderer>().Where(a=>!a.forceRenderingOff).ToArray();
 hide=hide.Concat(meshesHere).ToArray();foreach(var a in meshesHere)a.forceRenderingOff=true;
 var trees=all.Where(a=>a&&!a.forceRenderingOff&&V.Distance(new V(a.bounds.center.x,0,a.bounds.center.z),fence)<6&&a.bounds.size.y>6&&a.bounds.size.x<15).ToArray();
 hide=hide.Concat(trees).ToArray();foreach(var a in trees)a.forceRenderingOff=true;
 var falling=Object.Instantiate(panel.gameObject,inactive);Visual(falling);falling.transform.position=panel.transform.position;
 var ocho=Prop("Characters/Mutants/Ocho Mutant",fence);
 var anim=ocho.GetComponentInChildren<Animator>();
 var attack=AssetDatabase.LoadAssetAtPath<AnimationClip>(assets+"_Animations/Ocho Final/Ocho Idle.anim");
 gun.SetActive(true);Shot(55,()=>{attack.SampleAnimation(anim.gameObject,t*.71f);
 float impact=E(.4f,.63f);falling.transform.rotation=Quaternion.Euler(88*impact,0,9*impact)*panel.transform.rotation;
 ocho.transform.position=fence+f*(u*8-4)-up*(1.2f*(E(.29f,.49f)-E(.51f,.73f)));
 ocho.transform.rotation=Quaternion.Euler(6*(E(.26f,.5f)-E(.54f,.78f)),3*Sin(7*u),2*Sin(9*u));
 Spray(fence+up*4.25f,t-.76f,blood,10,.24f,85);
 View(fence+up*2.4f+f*(10+4.4f*u)+right*(2.8f-u*1.8f),fence+up*(5.35f+u*2+7.1f*E(.54f,.95f)),73,5*Sin(36*t)*(E(.38f,.48f)-E(.48f,.79f)));
 fill.transform.position=fence+up*11+right*3+f*7;fill.intensity=5.8f;
 gun.transform.SetPositionAndRotation(cam.transform.TransformPoint(.29f,-.34f+.04f*Sin(t*11),.57f),cam.transform.rotation*Quaternion.Euler(6+5*Sin(t*5),-8,-11));Snap();});
 foreach(var mat in new[]{red,gold,blood,glass})Object.DestroyImmediate(mat);
 }
 static System.Collections.Generic.List<Mesh> meshes=new();
 static bool render;
 const bool proof=false;
 static string filename;
 public static string Main(){
 if(!EditorApplication.isPlaying||SceneManager.GetActiveScene().name!="Main")return "Requires Main in Play Mode";
 var orig=SceneManager.GetActiveScene();var state=Random.state;var old=RenderTexture.active;
 cam=Camera.main;var trailer=Object.FindAnyObjectByType<TrailerConsoleActions>();
 var prior=trailer.CurrentPreset;var highlights=trailer.HighlightsHidden;var hud=trailer.HudHidden;
 var pose=new Pose(cam.transform.position,cam.transform.rotation);
 var angle=cam.fieldOfView;var target=cam.targetTexture;
 var urp=cam.GetUniversalAdditionalCameraData();var post=urp.renderPostProcessing;
 log="frame "+Time.frameCount+" post "+post;
 var scene=SceneManager.CreateScene("Reel "+Guid.NewGuid());
 try{
 trailer.SetHighlightsHidden(true);trailer.SetHudHidden(true);SceneManager.SetActiveScene(scene);Random.InitState(373);
 int width=proof?640:1920;
 rt=new RenderTexture(width,width*9/16,24);
 pixels=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
 cam.targetTexture=rt;urp.renderPostProcessing=true;
 Directory.CreateDirectory(dest);Shoot();
 return log+" complete";
 }catch(Exception e){return log+e;}
 finally{
 cam.transform.SetPositionAndRotation(pose.position,pose.rotation);cam.fieldOfView=angle;cam.targetTexture=target;urp.renderPostProcessing=post;
 foreach(var r in hide)if(r)r.forceRenderingOff=false;
 foreach(var m in meshes)Object.DestroyImmediate(m);
 SceneManager.SetActiveScene(orig);
 if(prior!=null)Look(prior);trailer.SetHighlightsHidden(highlights);trailer.SetHudHidden(hud);
 foreach(var go in scene.GetRootGameObjects())go.SetActive(false);
 SceneManager.UnloadSceneAsync(scene);
 RenderTexture.active=old;Object.DestroyImmediate(rt);Object.DestroyImmediate(pixels);Random.state=state;
 }
 }
}