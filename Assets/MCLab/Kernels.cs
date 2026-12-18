using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using System.Runtime.InteropServices;

namespace McLab
{
    // 05. x is contiguous. A block owns a disjoint range of cells and positive edges.
    internal struct Region
    {
        public const int Block=512;
        public int3 Start;
        public int W,Side;
        public float Step,Size,Iso;
        public int Nodes => Side*Side*Side;
        public int3 Local(int i) => new int3(i%Side,i/Side%Side,i/(Side*Side));
        public int Index(int3 p) => p.x+W*(p.y+W*p.z);
        public int Node(int3 p) => p.x+Side*(p.y+Side*p.z);
        public int Stride(int a) => a==0 ? 1 : a==1 ? W : W*W;
        public static int3 Axis(int a) => new int3(a==0?1:0,a==1?1:0,a==2?1:0);
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Vertex { public float3 Position,Normal; public float4 Color; }

    // 06. Strict math keeps the density comparisons and winding reproducible.
    [BurstCompile(FloatMode=FloatMode.Strict)]
    internal struct Classify : IJobParallelFor
    {
        public Region R;
        public int Shared;
        [ReadOnly] public NativeArray<float> D;
        [WriteOnly] public NativeArray<byte> Masks,Edges;
        public void Execute(int i)
        {
            int3 q=R.Local(i);
            int k=R.Index(q+R.Start),w=R.W,h=w*w,n=R.Side-1;
            float t=R.Iso;
            int m=0;
            if(math.all(q<n))
            {
                if(D[k]<t) m|=1;
                if(D[k+w]<t) m|=2;
                if(D[k+w+1]<t) m|=4;
                if(D[k+1]<t) m|=8;
                if(D[k+h]<t) m|=16;
                if(D[k+h+w]<t) m|=32;
                if(D[k+h+w+1]<t) m|=64;
                if(D[k+h+1]<t) m|=128;
            }
            Masks[i]=(byte)m;
            if(Shared==0) return;
            // 09. Each crossing is owned by the lower endpoint, including boundary edges.
            bool a=D[k]<t;
            int e=0;
            if(q.x<n && a!=(D[k+1]<t)) e|=1;
            if(q.y<n && a!=(D[k+w]<t)) e|=2;
            if(q.z<n && a!=(D[k+h]<t)) e|=4;
            Edges[i]=(byte)e;
        }
    }

    // 07. Exclusive offsets within one block, then an exclusive scan of block totals.
    [BurstCompile]
    internal struct CountBlocks : IJobParallelFor
    {
        public int Nodes,Shared;
        [ReadOnly] public NativeArray<byte> Masks,Edges,Lengths;
        [NativeDisableParallelForRestriction] public NativeArray<int> Offsets,EdgeOffsets;
        [WriteOnly] public NativeArray<int3> Blocks;
        public void Execute(int b)
        {
            int3 s=0;
            int end=math.min(Nodes,(b+1)*Region.Block);
            for(int i=b*Region.Block;i<end;i++)
            {
                int count=Lengths[Masks[i]];
                Offsets[i]=s.x;
                s.x+=count;
                if(count>0) s.z++;
                if(Shared==0) continue;
                EdgeOffsets[i]=s.y;
                s.y+=math.countbits((uint)Edges[i]);
            }
            Blocks[b]=s;
        }
    }

    [BurstCompile]
    internal struct Scan : IJob
    {
        public int Count;
        public NativeArray<int3> Blocks;
        public void Execute()
        {
            int3 total=0;
            for(int b=0;b<Count;b++)
            {
                int3 x=Blocks[b];
                Blocks[b]=total;
                total+=x;
            }
            Blocks[Count]=total;
        }
    }

    [BurstCompile(FloatMode=FloatMode.Strict)]
    internal struct Emit : IJobParallelFor
    {
        public Region R;
        public int Shared;
        [ReadOnly] public NativeArray<float> D;
        [ReadOnly] public NativeArray<float4> Palette;
        [ReadOnly] public NativeArray<int4> Lower;
        [ReadOnly] public NativeArray<byte> Masks,Edges,Lengths,Triangles;
        [ReadOnly] public NativeArray<int> Offsets,EdgeOffsets;
        [ReadOnly] public NativeArray<int3> Blocks;
        // The two MeshData views can share one safety handle. The scan assigns
        // disjoint ranges. Only this job owns these views until Complete().
        [WriteOnly,NativeDisableParallelForRestriction] public NativeArray<Vertex> Vertices;
        [WriteOnly,NativeDisableParallelForRestriction,NativeDisableContainerSafetyRestriction]
        public NativeArray<int> Indices;

        float3 Gradient(int3 p)
        {
            int k=R.Index(p);
            float3 g=0;
            for(int a=0;a<3;a++)
            {
                int h=R.Stride(a);
                int l=p[a]>0 ? h : 0, r=p[a]+1<R.W ? h : 0;
                g[a]=(D[k+r]-D[k-l])*(l==0||r==0 ? 1f : .5f);
            }
            return g;
        }
        Vertex Make(int3 p,int axis)
        {
            int k=R.Index(p);
            float u=D[k],delta=D[k+R.Stride(axis)]-u;
            float t=math.abs(delta)>1e-5f ? math.rcp(delta)*(R.Iso-u) : 0;
            int3 dir=Region.Axis(axis);
            float3 pos=((float3)p+(float3)dir*t)*R.Step-R.Size*.5f;
            float y=math.saturate(pos.y/R.Size+.5f)*(Palette.Length-1);
            int a=math.min(Palette.Length-2,(int)y);
            float3 normal=0;
            if(Shared!=0)
                normal=math.normalizesafe(math.lerp(Gradient(p),Gradient(p+dir),t));
            return new Vertex {Position=pos,Normal=normal,Color=math.lerp(Palette[a],Palette[a+1],y-a)};
        }
        Vertex Flat(int3 p,int edge)
        {
            int4 lo=Lower[edge];
            return Make(p+lo.xyz,lo.w);
        }
        public void Execute(int i)
        {
            int mask=Masks[i], len=Lengths[mask];
            int e=Shared==0 ? 0 : Edges[i];
            if(len==0 && e==0) return;
            int3 q=R.Local(i),p=q+R.Start;
            int3 start=Blocks[i/Region.Block];
            int dst=start.x+Offsets[i],row=mask*16;
            if(Shared!=0)
            {
                int v=start.y+EdgeOffsets[i];
                for(int a=0;a<3;a++) if((e&(1<<a))!=0) Vertices[v++]=Make(p,a);
                for(int j=0;j<len;j++)
                {
                    int4 lo=Lower[Triangles[row+j]];
                    int owner=R.Node(q+lo.xyz);
                    int rank=math.countbits((uint)(Edges[owner]&((1<<lo.w)-1)));
                    Indices[dst+j]=Blocks[owner/Region.Block].y+EdgeOffsets[owner]+rank;
                }
                return;
            }
            for(int j=0;j<len;j+=3)
            {
                Vertex a=Flat(p,Triangles[row+j]), b=Flat(p,Triangles[row+j+1]), c=Flat(p,Triangles[row+j+2]);
                float3 n=math.normalizesafe(math.cross(b.Position-a.Position,c.Position-a.Position));
                a.Normal=b.Normal=c.Normal=n;
                int v=dst+j;
                Vertices[v]=a; Vertices[v+1]=b; Vertices[v+2]=c;
                Indices[v]=v; Indices[v+1]=v+1; Indices[v+2]=v+2;
            }
        }
    }
}
