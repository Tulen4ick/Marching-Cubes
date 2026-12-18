using System;
using UnityEngine;
using Unity.Mathematics;
using Clock=System.Diagnostics.Stopwatch;

namespace McLab
{
    public enum Stage
    {
        S01Baseline=1,
        S03Reuse=3,
        S04Projected=4,
        S05Flat=5,
        S06Burst=6,
        S07Parallel=7,
        S08MeshData=8,
        S09Indexed=9,
        S10Chunks=10,
    }

    internal sealed class Session : IDisposable
    {
        public readonly Field Field;
        public float Iso;
        readonly int stage,limit;
        public int Mode=>stage;
        readonly Gradient palette;
        readonly MeshFilter target;
        readonly Mesh previous;
        readonly Managed managed=new Managed();
        readonly ProjectedField projected=new ProjectedField();
        readonly NativeMesher native=new NativeMesher();
        Mesh mesh;
        readonly Chunks chunks;
        bool dirty=true,first=true;
        int lastVertices,lastIndices;
        float last;
        public Session(MeshFilter root,Settings cfg,int cells,Stage mode,int block,Gradient colors,int budget)
        {
            stage=(int)mode;
            if(!Enum.IsDefined(typeof(Stage),mode) || block<1 || (stage==10 && (cells%block!=0 || cells/block>32)) || budget<3 || colors==null)
                throw new ArgumentException("Check chunk size, index budget and gradient.");
            target=root; previous=target.sharedMesh;
            Iso=cfg.threshold; limit=budget; palette=colors;
            Field=new Field(cells,cfg,stage>=5);
            try
            {
                target.sharedMesh=null;
                if(stage>=5)
                {
                    native.Init(stage==10?block:cells,stage>=9,colors);
                    if(stage!=10) mesh=Output.Create(root);
                }
                if(stage==10) chunks=new Chunks(root,cells,block);
            }
            catch {Dispose();throw;}
        }
        public void Fill(bool reference)
        {
            if(stage>=4 && !reference) projected.Fill(Field,stage);
            else
                Field.ReferenceFill(stage==1 && !reference);
            Mark(0,new int3(Field.N));
        }
        public void Mark(int3 lo,int3 hi)
        {
            dirty=true;
            chunks?.Mark(lo,hi);
        }
        // Replace a spherical set of samples. The same edit works in every version.
        public void Paint(int3 center,int radius,float value)
        {
            if(radius<1 || radius>Field.N || !math.isfinite(value) ||
                math.any(center<0) || math.any(center>Field.N)) throw new ArgumentException("Brush parameters");
            int3 lo=math.max(center-radius,0),hi=math.min(center+radius,Field.N);
            for(int z=lo.z;z<=hi.z;z++)
            for(int y=lo.y;y<=hi.y;y++)
            for(int x=lo.x;x<=hi.x;x++)
            {
                int3 d=new int3(x,y,z)-center;
                if(math.dot(d,d)<=radius*radius) Field.Put(x,y,z,value);
            }
            Mark(lo,hi);
        }
        public Sample Build(bool force)
        {
            if(!math.isfinite(Iso)) throw new ArgumentException("Invalid threshold");
            force|=first || last!=Iso;
            if(!dirty && !force) return new Sample {vertices=lastVertices,indices=lastIndices};
            long t=Clock.GetTimestamp();
            Sample result;
            if(stage==10) result=chunks.Build(Field,native,Iso,force,limit);
            else
            if(stage>=5) result=native.Build(Field,0,Field.N,Iso,mesh,stage,limit);
            else
                result=managed.Build(Field,target,Iso,palette,stage>=3,limit);
            first=dirty=false;last=Iso;
            lastVertices=result.vertices;lastIndices=result.indices;
            result.total=Sample.Since(t);
            return result;
        }
        public void Dispose()
        {
            if(target) target.sharedMesh=previous;
            managed.Dispose();
            projected.Dispose();
            native.Dispose();Output.Release(mesh);
            chunks?.Dispose();
            Field.Dispose();
        }
    }

    [DisallowMultipleComponent,RequireComponent(typeof(MeshFilter),typeof(MeshRenderer))]
    public sealed class McSurface : MonoBehaviour
    {
        public enum Generate { OnChange, Manual, Continuous }
        public Stage stage=Stage.S01Baseline;
        public Generate generate=Generate.OnChange;
        [Range(1,256)] public int cells=32;
        public int chunkSize=32,maxIndices=12000000;
        public Settings settings=Settings.Default;
        public Gradient colors=new Gradient();
        internal Session Current {get;private set;}
        bool reset=true;

        float observed;
        void OnValidate(){reset=true;}
        void OnDisable(){Close();}
        internal void Close(){Current?.Dispose();Current=null;reset=true;}
        internal Session Open(int n,Stage mode)
        {
            Close();
            Current=new Session(GetComponent<MeshFilter>(),settings,n,mode,chunkSize,colors,maxIndices);
            return Current;
        }
        internal bool Measuring;
        McBenchmark autoRun;
        bool BenchmarkEnabled() => autoRun && autoRun.isActiveAndEnabled && autoRun.runOnStart;
        void Start()
        {
            autoRun=GetComponent<McBenchmark>();
            if(BenchmarkEnabled() || Measuring) return;
            if(generate!=Generate.Manual) Rebuild();
        }
        void Update()
        {
            if(Measuring || BenchmarkEnabled()) return;
            if(generate==Generate.Manual) return;
            if(reset || generate==Generate.Continuous || stage==Stage.S01Baseline) Rebuild();
            else if(observed!=settings.threshold) SetThreshold(settings.threshold);
        }
        [ContextMenu("Rebuild")]
        public void Rebuild()
        {
            if(Measuring) return;
            if(reset || Current==null) Open(cells,stage);
            Current.Fill(false);
            Current.Iso=observed=settings.threshold;
            Current.Build(true);reset=false;
        }
        public void SetThreshold(float value)
        {
            if(Measuring) return;
            settings.threshold=observed=value;
            if(reset || Current==null) {Rebuild();return;}
            Current.Iso=value;Current.Build(false);
        }
        public void Paint(Vector3Int center,int radius,float density)
        {
            if(Measuring) return;
            if(reset || Current==null) Rebuild();
            Current.Paint(new int3(center.x,center.y,center.z),radius,density);
            Current.Build(false);
        }
        public void Invalidate(){reset=true;}
    }
}
