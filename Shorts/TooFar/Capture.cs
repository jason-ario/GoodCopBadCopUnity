using UnityEngine.Playables;
using UnityEngine.Animations;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.Rendering.Universal;
using Object=UnityEngine.Object;
using Random=UnityEngine.Random;

public static class TooFar {
 const string dest="/private/tmp/georgieRushes/", assets="Assets/_GoodCopBadCop/";
 static Camera cam;
 static Material eyeMaterial;
 static Texture2D pixels;
 static RenderTexture rt;
 static string log="";
 static void Call(object o,string name)=>o.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.Invoke(o,null);
 class Person {
  public GameObject root;
  readonly System.Collections.Generic.List<(SkinnedMeshRenderer r,Mesh mesh)> skins=new();
  public Animator rig;
  public Transform head=>rig.GetBoneTransform(HumanBodyBones.Head);
  public Person(string id, Vector3 pos){
   var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(assets+"_Prefabs/"+(id=="giorgi_1"?"Game Systems/Player.prefab":"Characters/NPCs/Suspect Gambler.prefab"));
   root=Object.Instantiate(prefab);
   if(id=="giorgi_1"){
    var appearance=new SerializedObject(root.GetComponent<PlayerAppearanceController>());
    foreach(var group in new[]{"_player1Objects","_player2Objects"}){
     var list=appearance.FindProperty(group);
     for(int j=0;j<list.arraySize;j++){
      var obj=(GameObject)list.GetArrayElementAtIndex(j).objectReferenceValue;
      log+=group+" "+obj.name+" ";
      obj.SetActive(group=="_player1Objects");
     }
    }
    var hats=new SerializedObject(root.GetComponent<PlayerHatController>());
    var choices=hats.FindProperty("hats");
    for(int j=0;j<choices.arraySize;j++)((GameObject)choices.GetArrayElementAtIndex(j).objectReferenceValue).SetActive(j==hats.FindProperty("_defaultHatIndex").intValue);
    var model=root.GetComponentsInChildren<Transform>(true).First(t=>t.name=="Giorgi 1");
    for(var tr=model;tr!=root.transform;tr=tr.parent){tr.gameObject.SetActive(true);log+=tr.name+"/";}
    foreach(Transform child in root.transform)if(!model.IsChildOf(child))child.gameObject.SetActive(false);
    foreach(var b in root.GetComponentsInChildren<Behaviour>())if(!(b is Animator))b.enabled=false;
    foreach(var r in root.GetComponentsInChildren<Renderer>()){
     r.enabled=r.name!="Radiation Mask" && r.transform.IsChildOf(model);
     log+=r.name+" ";
    }
   }
   root.transform.SetPositionAndRotation(pos,Quaternion.identity);
   rig=root.GetComponentsInChildren<Animator>().First(a=>a.isHuman);
   rig.cullingMode=AnimatorCullingMode.AlwaysAnimate;
   foreach(var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))r.updateWhenOffscreen=true;
   rig.runtimeAnimatorController=null;rig.Rebind();
   if(id=="giorgi_1"){
    log+=rig.name+" "+head.name+" "+head.position+" ";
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
   else foreach(var a in root.GetComponentsInChildren<Anomaly>(true)){
    if(a is RandomTumorAnomaly||a is RandomTentacleAnomaly||a is BlackEyesAnomaly||a is VomitAnomaly){
     if(a is BlackEyesAnomaly eyes){
      var r=(Renderer)new SerializedObject(eyes).FindProperty("headRenderer").objectReferenceValue;
      eyeMaterial=new Material(r.sharedMaterial);
      r.sharedMaterial=eyeMaterial;
      typeof(BlackEyesAnomaly).GetField("_materialInstance",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(eyes,eyeMaterial);
     }else Call(a,"Awake");
     a.InitializeDisabled();
    }
   }
  }
  public T Get<T>() where T:Anomaly=>root.GetComponentInChildren<T>(true);
  public void Pose(string clip,float time){
   var path=clip.EndsWith(".anim")? "_Umotion Projects/Umotion Animations/"+clip : "_Animations/"+(clip.Contains("/")?clip:"Character Animations/"+clip)+".fbx";
   var c=AssetDatabase.LoadAllAssetsAtPath(assets+path).OfType<AnimationClip>().First(a=>!a.name.StartsWith("__preview"));
   var p=root.transform.position;var q=root.transform.rotation;
   if(root.name.StartsWith("Player")){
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
 static void Photo(Vector3 aim,float size,float yaw,float roll){
  if(!render)return;
  var rot=Quaternion.Euler(0,180+yaw,roll);
  cam.transform.SetPositionAndRotation(aim-rot*Vector3.forward*size*1.38f,rot);
  cam.fieldOfView=40;
  if(filename=="0000")cam.Render();
  cam.Render();
  RenderTexture.active=rt;
  pixels.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);
  RenderTexture.active=null;
  File.WriteAllBytes(dest+filename+".jpg",pixels.EncodeToJPG(96));
 }
 static void Shoot(){
  var p=new Vector3(0,0,-14);
  var key=new GameObject().AddComponent<Light>();key.type=LightType.Directional;key.intensity=.55f;key.transform.rotation=Quaternion.Euler(30,145,0);
  var fill=new GameObject().AddComponent<Light>();fill.range=6;fill.intensity=.72f;fill.transform.position=p+new Vector3(-1,3,1.8f);
  var g=new Person("giorgi_1",p);
  var s=new Person("gambler",p);
  var up=Vector3.up;
  int frame=0;
  AnomalyRoutines.EditorSetTicking(true,1f/30);
  void Shot(int count,Action<float,float> sample){
   for(int i=0;i<count;i++,frame++){
    var u=(float)i/(count-1);
    render=!proof||i==count/2||i==0||i==count-1;
    filename=frame.ToString("D4");
    sample(i/30f,u);
   }
  }
  void Host(int n,string clip,float from,float rate,float wide,float tight,float angle,float tilt=0){
   g.root.SetActive(true);s.root.SetActive(false);
   Shot(n,(t,u)=>{
    g.Pose(clip,from+t*rate);
    var h=Mathf.Lerp(wide,tight,1-Mathf.Pow(1-u,3));
    Photo(g.head.position+up*(.10f-.17f*h),h,angle*(1-u*.65f),tilt*(1-u));
   });
  }
  void Guest(){
   g.root.SetActive(false);s.root.SetActive(true);
   s.Pose("Breathing Idle",0);
  }
  // Confession and checkpoint
  render=true;filename="warm";g.Pose("Talking",.32f);Photo(g.head.position,1.9f,0,0);
  Host(50,"Talking",.32f,1.25f,1.95f,1.52f,13,-4);
  Host(67,"Gestures/angry gesture",.14f,1.1f,1.44f,1.05f,-10,3);
  Host(39,"Pointing",.25f,1.3f,2.05f,1.72f,18);
  Guest();
  var shutters=Object.FindObjectsByType<Renderer>().Where(r=>r.name.StartsWith("RollingShutter")&&!r.forceRenderingOff).ToArray();
  try{
   foreach(var r in shutters)r.forceRenderingOff=true;
   s.root.transform.SetPositionAndRotation(new Vector3(1.53f,0,-9.22f),Quaternion.Euler(0,180,0));
   fill.transform.position=new Vector3(1.3f,3,-10.6f);
   Shot(48,(t,u)=>{
    s.Pose("Breathing Idle",t);
    Photo(new Vector3(1.69f,2.14f,-9.22f),3.3f-.85f*u,180,0);
   });
  }finally{
   foreach(var r in shutters)r.forceRenderingOff=false;
   s.root.transform.SetPositionAndRotation(p,Quaternion.identity);
   fill.transform.position=p+new Vector3(-1,3,1.8f);
  }
  Shot(48,(t,u)=>{
   s.Pose("Breathing Idle",1.6f+t);
   Photo(s.head.position+up*.07f,1.08f-.2f*u,18-28*u,0);
  });
  Host(54,"Gestures/dismissing gesture",.1f,1.15f,1.95f,1.7f,-15);
  // Fever, twitch, vomit, recoil
  Guest();
  Shot(27,(t,u)=>{
   s.Pose("Breathing Idle",t);
   Photo(s.head.position+up*.11f,.93f-.1f*u,-8,0);
  });
  Shot(36,(t,u)=>{
   s.Pose("Body Twitches/Body Twitch.anim",t*1.55f);
   Photo(s.head.position-up*.16f,1.7f,0,6*Mathf.Sin(u*13));
  });
  var v=s.Get<VomitAnomaly>();
  var particles=(ParticleSystem[])typeof(VomitAnomaly).GetField("_particles",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(v);
  Shot(39,(t,u)=>{
   s.Pose("Throw Up New.anim",.52f+t*.93f);
   foreach(var ps in particles){
    ps.gameObject.SetActive(true);
    ps.transform.position=s.head.position+Vector3.forward*.185f-up*.08f+Vector3.right*.021f;
    ps.transform.rotation=Quaternion.LookRotation(new Vector3(-.4f,-.85f,1));
    ps.Simulate(1f/30,false,t==0,false);
   }
   Photo(s.head.position-up*.19f,1.5f+.42f*u,12,5*u);
  });
  foreach(var ps in particles)ps.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
  Host(18,"Shocked",.31f,1.55f,1.65f,1.31f,12,-6);
  Host(42,"Gestures/sarcastic head nod",.2f,1.2f,1.22f,1.13f,0);
  // Rapid symptom reveals
  Guest();
  s.Get<BlackEyesAnomaly>().ActivateAnomaly();
  Shot(42,(t,u)=>{
   s.Pose("Breathing Idle",t);
   AnomalyRoutines.EditorTick(.065f);
   Photo(s.head.position+up*.105f,1.04f-.43f*Mathf.Sqrt(u),-6+10*u,0);
  });
  s.Get<BlackEyesAnomaly>().InitializeDisabled();
  s.Get<RandomTumorAnomaly>().ActivateWithIndices(Enumerable.Range(0,15).ToArray());
  Shot(48,(t,u)=>{
   s.Pose("Breathing Idle",t);
   Photo(s.head.position+up*(.03f-.53f*u),1.18f+.86f*u,-24+30*u,-5);
  });
  s.Get<RandomTumorAnomaly>().InitializeDisabled();
  s.Get<RandomTentacleAnomaly>().ActivateWithIndices(Enumerable.Range(0,15).ToArray());
  Shot(42,(t,u)=>{
   s.Pose("Body Twitches/Body Twitch.anim",t*.85f);
   Photo(s.head.position-up*.32f,1.55f+.7f*Mathf.Sqrt(u),15-28*u,5);
  });
  s.Get<RandomTentacleAnomaly>().InitializeDisabled();
  // Developer aside and macro inspection
  Host(79,"Gvanca@Talking",.15f,1.1f,1.78f,1.45f,-17);
  Host(40,"Pointing",.7f,1.28f,1.64f,1.37f,8);
  Guest();
  var worm=s.Get<SubdermalWormAnomaly>();
  worm.ActivateWithSeed(11);
  for(int j=0;j<25;j++)AnomalyRoutines.EditorTick(.04f);
  void Crawl(float t){
   s.Pose("Breathing Idle",t);
   AnomalyRoutines.EditorTick(.055f);
  }
  Shot(60,(t,u)=>{
   Crawl(t);
   Photo(s.head.position+up*.118f,.91f-.32f*u,15-30*u,0);
  });
  void Scan(int mode){
   cam.clearFlags=CameraClearFlags.SolidColor;
   var x=cam.gameObject.AddComponent<XRayCamera>();
   x.ConfigureForPreview(AssetDatabase.LoadAssetAtPath<GameObject>(assets+"_Prefabs/X Ray Machine.prefab").GetComponentInChildren<XRayCamera>(true),rt);
   x.SetMode(mode);x.ScanPreviewRoot(s.root);
  }
  void ResetCamera(){
   Object.DestroyImmediate(cam.gameObject);
   CameraSetup();
  }
  Scan(1);
  Shot(65,(t,u)=>{
   Crawl(t+2);
   Photo(s.head.position+up*.117f,.62f+.18f*u,-15+38*u,0);
  });
  ResetCamera();worm.InitializeDisabled();
  Host(43,"Being Cocky",.6f,1.25f,1.56f,1.25f,0);
  Host(31,"Pointing",.41f,1.4f,2,1.66f,-18);
  Guest();
  s.Get<RottingOrgansAnomaly>().ActivateWithSeed(43);
  Scan(2);
  Shot(72,(t,u)=>{
   s.Pose("Breathing Idle",t);
   Photo(s.head.position-up*.71f,2.4f-1.39f*(1-Mathf.Pow(1-u,3)),12-22*u,0);
  });
  ResetCamera();
  Host(42,"Gestures/look away gesture",.28f,1.25f,1.31f,1.27f,10);
  Host(68,"Shrugging (1)",0,.87f,2,1.68f,0);
  log+="Frames "+frame;
 }
 static System.Collections.Generic.List<Mesh> meshes=new();
 static bool render;
 const bool proof=false;
 static string filename;
 static void CameraSetup(){
  cam=new GameObject("Portrait").AddComponent<Camera>();
  cam.enabled=false;cam.nearClipPlane=.015f;cam.farClipPlane=100;
  cam.GetUniversalAdditionalCameraData().renderPostProcessing=false;
  cam.targetTexture=rt;
 }
 public static string Main(){
  if(SceneManager.GetActiveScene().name!="Main")return "Open Main first";
  if(EditorApplication.isPlayingOrWillChangePlaymode||AnomalyRoutines.EditorRoutineCount>0) return "busy";
  var orig=SceneManager.GetActiveScene();var state=Random.state;var old=RenderTexture.active;
  var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);
  try{
   SceneManager.SetActiveScene(scene);
   Random.InitState(373);
   AnomalyRoutines.EditorBeginSimulation(scene);
   int width=proof?270:1080;
   rt=new RenderTexture(width,width*16/9,24);
   pixels=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
   CameraSetup();
   Directory.CreateDirectory(dest);Shoot();
   return log;
  }catch(Exception e){return log+e;}
  finally{
   AnomalyRoutines.EditorSetTicking(false,0);AnomalyRoutines.EditorEndSimulation();
   if(eyeMaterial)Object.DestroyImmediate(eyeMaterial);
   foreach(var m in meshes)Object.DestroyImmediate(m);
   SceneManager.SetActiveScene(orig);EditorSceneManager.CloseScene(scene,true);
   RenderTexture.active=old;Object.DestroyImmediate(rt);Object.DestroyImmediate(pixels);Random.state=state;
  }
 }
}
