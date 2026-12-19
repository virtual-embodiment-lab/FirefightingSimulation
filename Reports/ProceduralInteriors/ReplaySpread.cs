using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using Normal.Realtime;
using Ignis;
using Object=UnityEngine.Object;

[InitializeOnLoad]
public static class ReplaySpread
{
 const string Key="ResidentialSweep.play";
 static int phase;
 static float when, stopped, cutTime;
 static string Mode => Environment.GetEnvironmentVariable("AUDIT_MODE") ?? "control";
 static HashSet<FlammableObject> beforeSuppression, outsideAtCut;
 static FlammableObject survivor;
 static bool Burning(FlammableObject f) => f.onFire && !f.IsExtinguished() && !f.hasBurnedOut();
 static void Stop(FlammableObject f){
  // Ignis expands an existing wet patch by the increment. A second large
  // starting radius at the same center would leave the first radius unchanged.
  float dose=f.GetObjectApproxSize()*f.fullExtinguishToughness+1f;
  if(f.GetPutOutRadius()>=.05f)f.IncrementalExtinguish(f.GetPutOutCenter(),.01f,dose);
  else f.IncrementalExtinguish(f.GetFireOrigin(),dose,dose);
  if(Burning(f))throw new Exception($"Knockdown did not register on {f.name}");
 }
 static int index => int.Parse(Environment.GetEnvironmentVariable("AUDIT_SAMPLE"));
 static ReplaySpread(){if(SessionState.GetBool(Key,false))EditorApplication.update+=Tick;}
 public static void Go(){
  var scene=EditorSceneManager.OpenScene("Assets/Scenes/Scenarios/Base.unity");
  var gen=GameObject.Find("RoomGenerator").GetComponent<RoomGeneration>();
  int i=index-1;
  gen.currentSeed=10007+i*7919;gen.numberOfFloors=i<50?1:2;gen.identicalFloors=i>=75;gen.generateHallways=i%2==0;
  gen.GenerateAllRooms(false);
  if(!EditorSceneManager.SaveScene(scene,"Assets/HouseForAudit.unity"))throw new Exception("Save failed");
  scene=EditorSceneManager.OpenScene("Assets/HouseForAudit.unity");
  var rt=Object.FindFirstObjectByType<Realtime>();
  var so=new SerializedObject(rt);
  so.FindProperty("_joinRoomOnStartOptions._enabled").boolValue=false;
  so.FindProperty("_joinRoomOnStart").boolValue=false;
  so.ApplyModifiedPropertiesWithoutUndo();
  var room=GameObject.Find("RoomGenerator");var flame=GameObject.Find("FlameEngine");
  foreach(var root in scene.GetRootGameObjects()){
   if(root==rt.gameObject){
    foreach(var b in root.GetComponentsInChildren<Behaviour>(true))if(!(b is Realtime))b.enabled=false;
   }else if(root==room){foreach(var b in room.GetComponents<MonoBehaviour>())b.enabled=false;}
   else if(root!=flame)root.SetActive(false);
  }
  var cam=new GameObject("TestCam");cam.tag="MainCamera";cam.AddComponent<Camera>();cam.transform.position=new Vector3(6,1.55f,4);
  SessionState.SetBool(Key,true); SessionState.SetFloat("Audit.begin",(float)EditorApplication.timeSinceStartup);
  EditorApplication.update+=Tick;
  EditorApplication.EnterPlaymode();
 }
 static void Finish(int result) {
  SessionState.SetBool(Key,false);EditorApplication.update-=Tick;
  EditorApplication.Exit(result);
 }
 static void Tick(){
  try{
   if(EditorApplication.timeSinceStartup-SessionState.GetFloat("Audit.begin",0)>110){Debug.LogError("TEST timeout "+phase);Finish(1);return;}
   if(!EditorApplication.isPlaying||Time.frameCount<5||Time.time<when)return;
   var t=Object.FindFirstObjectByType<FireSpreadTimeline>();
   if(t==null)return;
   var rt=Object.FindFirstObjectByType<Realtime>();
   if(phase==0){
    if(rt.connected)throw new Exception("Expected offline start");
    rt.Connect("Offline spread audit",new Room.ConnectOptions{offlineMode=true});phase=1;return;
   }
   // The synchronized start lights the stove while local Ignis simulation
   // is still disabled. Authority restores local input on the following Update.
   if(phase==1 && (!t.HasStarted || t.ElapsedSeconds<.5f))return;
   if(Mode=="room" && phase<5){
    // Run the real Ignis lifecycle and the spread model together, without
    // SkipAhead. Shut down the kitchen after fire escapes to another room.
    var kitchen=t.origin.transform.parent;
    var live=t.exposure.targets.Select(a=>a.fire).Where(Burning).ToArray();
    var outside=live.Where(f=>f.transform.parent!=kitchen).ToHashSet();
    if(phase==1){
     Time.timeScale=4f;
     if(outside.Count==0)return;
     cutTime=t.ElapsedSeconds;
     outsideAtCut=outside;
     survivor=outside.First();
     foreach(var f in live.Where(f=>f.transform.parent==kitchen))Stop(f);
     Debug.Log($"TEST kitchen out at {cutTime:F2}, outside={outside.Count}, suppressed={live.Length-outside.Count}");
     phase=2;return;
    }
    if(t.ElapsedSeconds<cutTime+20f)return;
    if(Burning(t.origin)||!Burning(survivor)||!outside.Except(outsideAtCut).Any())
        throw new Exception("Established fire failed to spread independently after kitchen knockdown");
    Debug.Log($"TEST room spread time={t.ElapsedSeconds:F2} outside={outside.Count}");
    Time.timeScale=1f;
    beforeSuppression=t.exposure.targets.Skip(1).Select(a=>a.fire)
        .Where(f=>f.onFire||f.IsExtinguished()||f.hasBurnedOut()).ToHashSet();
    foreach(var f in live)Stop(f);
    when=Time.time+.75f;phase=5;return;
   }
   var s=t.BuildSchedule();
   var fires=t.exposure.targets.Skip(1).Select(a=>a.fire).ToArray();
   var active=fires.Where(Burning).ToHashSet();
   Debug.Log($"TEST phase={phase} mode={Mode} seed={t.GetComponent<HouseLayoutData>().seed} t={t.ElapsedSeconds:F2} active={active.Count}/{fires.Length} upstairs={active.Count(f=>f.transform.parent.parent.name=="Floor_1")}");
   if(phase==1){
    if(!Burning(t.origin))throw new Exception("Missing origin");
    if(Mode=="partial"){
     float threshold=t.origin.GetObjectApproxSize()*t.origin.fullExtinguishToughness*.5f;
     t.origin.IncrementalExtinguish(t.origin.GetFireOrigin(),threshold*.65f,0);
     float fraction=t.origin.GetPutOutRadius()/threshold;
     if(!float.IsFinite(fraction)||Mathf.Abs(fraction-.65f)>.001f)throw new Exception($"Spray did not register ({fraction})");
     Debug.Log($"TEST partial coverage={fraction:F2}");
     t.SkipAhead(s[0].catchesAt+1f-t.ElapsedSeconds);
    }else t.SkipAhead(s[0].catchesAt-2f-t.ElapsedSeconds);
    when=Time.time+.15f;phase++;return;
   }
   if(phase==2){
    if(active.Count!=0 || !Burning(t.origin))throw new Exception("Unexpected fire state before first catch");
    if(Mode=="early"||Mode=="partial"){
     if(Mode=="partial" && t.ElapsedSeconds<s[0].catchesAt)throw new Exception("Did not pass nominal ignition");
     beforeSuppression=active;Stop(t.origin);when=Time.time+.75f;phase=5;return;
    }
    t.SkipAhead(s[0].catchesAt+.05f-t.ElapsedSeconds);when=Time.time+.1f;phase++;return;
   }
   if(phase==3){
    if(!active.Contains(s[0].fire)||!active.SetEquals(s.Where(e=>e.catchesAt<=t.ElapsedSeconds).Select(e=>e.fire)))
        throw new Exception("First fire mismatch");
    if(Mode=="cut"){
     cutTime=t.ElapsedSeconds;
     Stop(t.origin);
     t.SkipAhead(t.exposure.horizon-t.ElapsedSeconds);
    }else t.SkipAhead((index==89?s[s.Count/2].catchesAt:s.Last().catchesAt)+.2f-t.ElapsedSeconds);
    when=Time.time+.65f;phase++;return;
   }
   if(phase==4){
    if(Mode=="cut"){
     var sim=new FireExposure.Simulation(t.exposure);
     sim.Observe(0,true,1f);
     while(sim.Seconds+FireExposure.Step<=t.exposure.horizon){
      if(sim.Seconds+FireExposure.Step>cutTime)sim.Observe(0,true,0);
      sim.Advance((path,time)=>true);
     }
     if(Burning(t.origin)||!Burning(s[0].fire))throw new Exception("Stove intervention affected established flame");
     if(!active.SetEquals(fires.Where((f,i)=>sim.HasCaught(i+1))))throw new Exception("Wrong spread after stove intervention");
    }else if(!active.SetEquals(s.Where(e=>e.catchesAt<=t.ElapsedSeconds).Select(e=>e.fire)))
       throw new Exception("Wrong set of ignitions");
    beforeSuppression=active;
    foreach(var f in t.GetComponentsInChildren<FlammableObject>())if(Burning(f))Stop(f);
    when=Time.time+.75f;phase++;return;
   }
   if(phase==5){
    stopped=t.ElapsedSeconds;when=Time.time+.6f;phase++;return;
   }
   if(phase==6){
    if(t.ElapsedSeconds!=stopped)throw new Exception("Timer still running after suppression");
    t.SkipAhead(700);when=Time.time+.5f;phase++;return;
   }
   if(phase==7){
    if(Burning(t.origin)||active.Count!=0||fires.Any(f=>!beforeSuppression.Contains(f)&&f.onFire))
       throw new Exception("Spread after suppression");
    Debug.Log($"TEST PASS {index} {Mode} caught={beforeSuppression.Count} after {t.GetComponentsInChildren<FlammableObject>().Count(f=>f.IsExtinguished())} extinguished");
    Finish(0);
   }
  }catch(Exception e){Debug.LogException(e);Finish(1);}
 }
}
