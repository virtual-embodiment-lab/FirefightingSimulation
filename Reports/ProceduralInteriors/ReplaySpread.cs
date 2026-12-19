using System;
using System.Linq;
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
 static float when, stopped;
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
   if(phase==1 && !t.HasStarted)return;
   var s=t.BuildSchedule();
   Debug.Log($"TEST phase={phase} seed={t.GetComponent<HouseLayoutData>().seed} t={t.ElapsedSeconds:F2} {t.origin.name} active={s.Count(e=>e.fire.onFire)}/{s.Count} upstairs={s.Count(e=>e.fire.onFire && e.fire.transform.parent.parent.name=="Floor_1")}");
   if(phase==1){
    if(!t.origin.onFire)throw new Exception("Missing origin");
    t.SkipAhead(s[0].catchesAt-2f-t.ElapsedSeconds);when=Time.time+.2f;phase++;return;
   }
   if(phase==2){
    if(s.Any(e=>e.fire.onFire))throw new Exception("Early catch");
    t.SkipAhead(s[0].catchesAt+.1f-t.ElapsedSeconds);when=Time.time+.45f;phase++;return;
   }
   if(phase==3){
    if(!s[0].fire.onFire||s.Skip(1).Any(e=>e.fire.onFire))throw new Exception("First fire mismatch");
    t.SkipAhead((index==89?s[s.Count/2].catchesAt:s.Last().catchesAt)+.2f-t.ElapsedSeconds);
    when=Time.time+.8f;phase++;return;
   }
   if(phase==4){
    if(!s.All(e=>e.fire.onFire==(e.catchesAt<=t.ElapsedSeconds)))throw new Exception("Wrong catch count");
    foreach(var f in t.GetComponentsInChildren<FlammableObject>())if(f.onFire)f.IncrementalExtinguish(f.GetFireOrigin(),1000,1000);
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
    if(s.Any(e=>e.catchesAt>stopped&&e.fire.onFire))throw new Exception("Fire spread after suppression");
    Debug.Log($"TEST PASS {index} after {t.GetComponentsInChildren<FlammableObject>().Count(f=>f.IsExtinguished())} extinguished");
    Finish(0);
   }
  }catch(Exception e){Debug.LogException(e);Finish(1);}
 }
}
