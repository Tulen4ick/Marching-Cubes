using System;
using System.Collections;
using System.IO;
using UnityEngine;
using Unity.Profiling;
using Unity.Mathematics;
using Clock=System.Diagnostics.Stopwatch;

namespace McLab
{
    // 02. Do one generation per frame. Export only after the sampling window.
    [DisallowMultipleComponent,RequireComponent(typeof(McSurface))]
    public sealed class McBenchmark : MonoBehaviour
    {
        public enum Test { FrozenField, Full, LocalEdit, Threshold, Static }
        public Test scenario=Test.FrozenField;
        public bool runOnStart=true;
        [Tooltip("Leave empty to use the current McSurface stage.")]
        public Stage[] stages=Array.Empty<Stage>();
        public int[] sizes={32,64,128,256};
        [Min(0)] public int warmup=5;
        [Min(1)] public int samples=30,repetitions=1;
        public bool shortLargeRuns=true;
        public float maxSecondsPerCase=120;
        public bool unlockFps=true;
        McSurface surface;
        IEnumerator run;
        int oldVsync,oldFps;
        bool running;
        string folder;
        readonly FrameTiming[] timing=new FrameTiming[1];
        readonly ProfilerRecorder[] counters=new ProfilerRecorder[4];
        readonly string[] names={"GC Allocated In Frame","System Used Memory","Gfx Used Memory","Mesh Memory"};

        // Available stages up to this step. This only changes Inspector settings.
        [ContextMenu("Preset - five checkpoints")]
        public void Preset()
        {
            if(running) return;
            var list=new System.Collections.Generic.List<Stage>();
            foreach(Stage m in Enum.GetValues(typeof(Stage)))
            {
                int k=(int)m;
                if(k==1||k==3||k==6||k==9||k==10) list.Add(m);
            }
            stages=list.ToArray();sizes=new[]{32,64,128,256};
            scenario=Test.FrozenField;warmup=5;samples=30;repetitions=1;
            shortLargeRuns=true;runOnStart=true;
#if UNITY_EDITOR
            if(!Application.isPlaying) UnityEditor.EditorUtility.SetDirty(this);
#endif
        }
        void Start(){ if(runOnStart) Begin(); }
        [ContextMenu("Run benchmark in Play Mode")]
        public void Begin()
        {
            if(!Application.isPlaying || running) return;
            surface=GetComponent<McSurface>();
            if(!surface.enabled) {Debug.LogError("Enable McSurface.");return;}
            oldVsync=QualitySettings.vSyncCount; oldFps=Application.targetFrameRate;
            if(unlockFps){QualitySettings.vSyncCount=0; Application.targetFrameRate=-1;}
            surface.Measuring=running=true;
            run=Cases();
        }
        void Update()
        {
            if(!running) return;
            try
            {
                if(!surface || !surface.enabled || !run.MoveNext()) Finish();
            }
            catch(Exception e){Debug.LogException(e);Finish();}
        }
        void OnDisable()=>Finish();
        void Finish()
        {
            if(!running) return;
            running=false;
            (run as IDisposable)?.Dispose();run=null;
            for(int i=0;i<counters.Length;i++) if(counters[i].Valid) counters[i].Dispose();
            if(surface) { surface.Close();surface.Measuring=false; }
            QualitySettings.vSyncCount=oldVsync;Application.targetFrameRate=oldFps;
            Debug.Log("MC Lab finished or stopped. "+folder);
        }
        long Read(int i) => counters[i].Valid && counters[i].Count>0 ? counters[i].LastValue : -1;
        IEnumerator Cases()
        {
            folder=Path.Combine(Application.persistentDataPath,"MC-Lab",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-ffff"));
            Directory.CreateDirectory(folder);
            for(int i=0;i<names.Length;i++)
                try { counters[i]=(!Application.isEditor && !Debug.isDebugBuild && i!=1) ? default : ProfilerRecorder.StartNew(ProfilerCategory.Memory,names[i],1); }
                catch(ArgumentException) {counters[i]=default;}
            var modes=stages==null||stages.Length==0? new[]{surface.stage}:stages;
            Reports.Start(folder,surface,this);
            Debug.Log("MC Lab output "+folder);
            int id=0;
            for(int rep=0;rep<repetitions;rep++)
            foreach(int n in sizes)
            foreach(Stage mode in modes)
            {
                string key=(++id).ToString("D3")+"_"+mode+"_"+n;
                File.WriteAllText(Path.Combine(folder,"pending.txt"),key);
                var test=Measure(key,n,mode);
                while(true)
                {
                    bool more;
                    try {more=test.MoveNext();}
                    catch(Exception ex)
                    {
                        Reports.Error(folder,key,ex);Debug.LogException(ex);break;
                    }
                    if(!more) break;
                    yield return null;
                }
                surface.Close();
                File.Delete(Path.Combine(folder,"pending.txt"));
                yield return null;
            }
        }

        Sample Step(Session s,int i)
        {
            long t=Clock.GetTimestamp();
            double setup=0;
            bool full=scenario==Test.Full || (scenario==Test.Static && s.Mode==1);
            if(full) {s.Fill(false);setup=Sample.Since(t);}
            if(scenario==Test.LocalEdit)
            {
                int n=s.Field.N;
                int y=s.Field.S.shape==Shape.Sphere ? (int)math.round(n*.847f) : n/2;
                s.Paint(new int3(n/2,y,n/2),math.max(1,n/32),s.Iso+((i&1)==0?-1f:1f));
                setup=Sample.Since(t);
            }
            if(scenario==Test.Threshold)
                s.Iso=s.Field.S.threshold+s.Field.S.size*.04f*math.sin(i*.25f);
            var b=s.Build(full || scenario==Test.FrozenField);
            b.total=Sample.Since(t);b.field=setup;
            return b;
        }

        IEnumerator Measure(string key,int n,Stage mode)
        {
            var s=surface.Open(n,mode);
            s.Fill(scenario!=Test.Full);
            uint hash=s.Field.Fingerprint();
            int count=math.max(1,samples),skip=math.max(0,warmup);
            if(shortLargeRuns && n>=128 && (scenario!=Test.Static || mode==Stage.S01Baseline))
            {
                count=math.min(count,n>=256?5:15);
                skip=math.min(skip,n>=256?1:3);
            }
            var frames=new Reading[count];
            long started;
            if(scenario==Test.Static) s.Build(true);
            for(int i=0;i<skip;i++)
            {
                Step(s,i);yield return null;
            }
            // Restore deterministic inputs after edits. Retain allocated buffers.
            if(scenario==Test.LocalEdit) {s.Fill(true);s.Build(true);}
            if(scenario==Test.Threshold) {s.Iso=s.Field.S.threshold;s.Build(true);}
            bool timed=FrameTimingManager.IsFeatureEnabled();
            for(int j=0;j<8;j++)
            {
                if(timed) FrameTimingManager.CaptureFrameTimings();
                yield return null;
            }
            ulong last=0;
            int done=0;
            const int lag=4;
            started=Clock.GetTimestamp();
            int collections=GC.CollectionCount(0);
            for(int i=0;i<count+lag;i++)
            {
                long t=Clock.GetTimestamp();
                if(timed) FrameTimingManager.CaptureFrameTimings();
                if(timed && FrameTimingManager.GetLatestTimings(1,timing)>0)
                {
                    var item=timing[0];
                    if(i>=lag && item.frameStartTimestamp>last)
                    {
                        frames[i-lag].cpu=item.cpuMainThreadFrameTime;
                        frames[i-lag].gpu=item.gpuFrameTime;
                    }
                    last=item.frameStartTimestamp;
                }
                if(i<count) frames[i].sample=Step(s,i);
                yield return null;
                if(i>=count) continue;
                frames[i].ms=Sample.Since(t);
                frames[i].gc=Read(0);frames[i].ram=Read(1);frames[i].gfx=Read(2);frames[i].mesh=Read(3);
                done++;
                if(maxSecondsPerCase>0 && Sample.Since(started)>maxSecondsPerCase*1000)
                    count=done; // Soft stop between frames. Never interrupt a running job.
            }
            int gc=GC.CollectionCount(0)-collections;
            uint end=s.Field.Fingerprint();
            Reports.Save(folder,key,n,mode,scenario,hash,end,frames,done,gc);
        }
    }

    internal struct Reading
    {
        public Sample sample;
        public long gc,ram,gfx,mesh;
        public double ms,cpu,gpu;
    }
}
