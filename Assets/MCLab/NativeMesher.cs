using System;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using Clock=System.Diagnostics.Stopwatch;
using T=MarchingCubesTables;

namespace McLab
{
    internal sealed class NativeMesher : IDisposable
    {
        NativeArray<byte> masks,edges,lengths,triangles;
        NativeArray<int> offsets,edgeOffsets;
        NativeArray<int3> blocks;
        NativeArray<int4> lower;
        NativeArray<float4> palette;
        NativeArray<Vertex> vertices;
        NativeArray<int> indices;
        readonly VertexAttributeDescriptor[] layout={
            new VertexAttributeDescriptor(VertexAttribute.Position,VertexAttributeFormat.Float32,3),
            new VertexAttributeDescriptor(VertexAttribute.Normal,VertexAttributeFormat.Float32,3),
            new VertexAttributeDescriptor(VertexAttribute.Color,VertexAttributeFormat.Float32,4)
        };

        static void Ensure<U>(ref NativeArray<U> a,int count) where U:struct
        {
            if(a.IsCreated && a.Length>=count) return;
            if(a.IsCreated) a.Dispose();
            a=new NativeArray<U>(count,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
        }
        public void Init(int n,bool shared,Gradient colors)
        {
            int nodes=(n+1)*(n+1)*(n+1);
            Ensure(ref masks,nodes); Ensure(ref offsets,nodes);
            Ensure(ref edges,shared?nodes:1); Ensure(ref edgeOffsets,shared?nodes:1);
            Ensure(ref blocks,2+nodes/Region.Block);
            Ensure(ref lengths,256); Ensure(ref triangles,4096); Ensure(ref lower,12);
            Ensure(ref palette,1025);
            for(int i=0;i<palette.Length;i++)
            {
                Color c=colors.Evaluate(i/(float)(palette.Length-1));
                palette[i]=new float4(c.r,c.g,c.b,c.a);
            }
            for(int i=0;i<256;i++)
            {
                int j=0;
                for(;j<16 && T.triTable[i,j]>=0;j++) triangles[i*16+j]=(byte)T.triTable[i,j];
                lengths[i]=(byte)j;
            }
            for(int e=0;e<12;e++)
            {
                int3 a=(int3)(float3)T.vertexTable[T.edgePairs[e,0]];
                int3 b=(int3)(float3)T.vertexTable[T.edgePairs[e,1]];
                lower[e]=new int4(math.min(a,b),a.x!=b.x?0:a.y!=b.y?1:2);
            }
        }

        // 05 calls Execute directly. 06 runs a Burst job on this thread. 07 schedules the chain.
        static void Dispatch<TJob>(TJob job,int length,int batch,int stage,ref JobHandle chain)
            where TJob:struct,IJobParallelFor
        {
            if(stage>=7) chain=job.Schedule(length,batch,chain);
            else if(stage==6) job.Run(length);
            else for(int i=0;i<length;i++) job.Execute(i);
        }
        static void Finish(ref JobHandle chain,ref Sample s)
        {
            long t=Clock.GetTimestamp();
            chain.Complete(); chain=default;
            s.wait+=Sample.Since(t);
        }

        public Sample Build(Field f,int3 start,int n,float iso,Mesh mesh,int stage,int limit)
        {
            long t=Clock.GetTimestamp();
            int shared=stage>=9 ? 1 : 0;
            Region r=new Region{Start=start,W=f.W,Side=n+1,Step=f.Step,Size=f.S.size,Iso=iso};
            int count=(r.Nodes+Region.Block-1)/Region.Block;
            Sample s=new Sample{cells=n*n*n,rebuilt=1};
            JobHandle chain=default;
            Mesh.MeshDataArray data=default;
            bool owns=false;
            try
            {
                Dispatch(new Classify{R=r,D=f.Data,Shared=shared,Masks=masks,Edges=edges},
                    r.Nodes,256,stage,ref chain);
                Dispatch(new CountBlocks{Nodes=r.Nodes,Shared=shared,Masks=masks,Edges=edges,Lengths=lengths,
                    Offsets=offsets,EdgeOffsets=edgeOffsets,Blocks=blocks},count,2,stage,ref chain);
                var scan=new Scan{Count=count,Blocks=blocks};
                if(stage>=7) {chain=scan.Schedule(chain); Finish(ref chain,ref s);}
                else if(stage==6) scan.Run();
                else scan.Execute();

                int3 totals=blocks[count];
                s.indices=totals.x; s.vertices=shared==1?totals.y:totals.x; s.active=totals.z;
                if(s.indices>limit) throw new InvalidOperationException("Index budget exceeded.");
                if(s.indices==0)
                {
                    s.algorithm=Sample.Since(t); t=Clock.GetTimestamp();
                    mesh.Clear(); s.apply=Sample.Since(t); return s;
                }
                var emit=new Emit{R=r,D=f.Data,Shared=shared,Masks=masks,Edges=edges,
                    Lengths=lengths,Triangles=triangles,Offsets=offsets,EdgeOffsets=edgeOffsets,
                    Blocks=blocks,Palette=palette,Lower=lower};
                // 08. Write directly to both MeshData streams once counts are known.
                if(stage>=8)
                {
                    data=Mesh.AllocateWritableMeshData(1); owns=true;
                    Mesh.MeshData view=data[0];
                    view.SetVertexBufferParams(s.vertices,layout);
                    view.SetIndexBufferParams(s.indices,IndexFormat.UInt32);
                    emit.Vertices=view.GetVertexData<Vertex>();
                    emit.Indices=view.GetIndexData<int>();
                }
                else
                {
                    Ensure(ref vertices,s.vertices); Ensure(ref indices,s.indices);
                    emit.Vertices=vertices; emit.Indices=indices;
                }
                Dispatch(emit,r.Nodes,128,stage,ref chain);
                if(stage>=7) Finish(ref chain,ref s);
                s.algorithm=Sample.Since(t); t=Clock.GetTimestamp();
                var bounds=new Bounds((float3)f.Point(start.x,start.y,start.z)+n*f.Step*.5f,
                    Vector3.one*(n*f.Step+1e-4f));
                var sub=new SubMeshDescriptor(0,s.indices){bounds=bounds,vertexCount=s.vertices};
                const MeshUpdateFlags flags=MeshUpdateFlags.DontRecalculateBounds;
                if(stage>=8)
                {
                    Mesh.MeshData view=data[0];
                    view.subMeshCount=1;
                    view.SetSubMesh(0,sub,flags);
                    Mesh.ApplyAndDisposeWritableMeshData(data,mesh,flags); owns=false;
                }
                else
                {
                    mesh.SetVertexBufferParams(s.vertices,layout);
                    mesh.SetIndexBufferParams(s.indices,IndexFormat.UInt32);
                    mesh.SetVertexBufferData(vertices,0,0,s.vertices,0,flags);
                    mesh.SetIndexBufferData(indices,0,0,s.indices,flags);
                    mesh.subMeshCount=1; mesh.SetSubMesh(0,sub,flags);
                }
                mesh.bounds=bounds;
                s.apply=Sample.Since(t);
                return s;
            }
            finally
            {
                chain.Complete();
                if(owns) data.Dispose();
            }
        }
        public void Dispose()
        {
            if(masks.IsCreated) masks.Dispose();
            if(edges.IsCreated) edges.Dispose();
            if(lengths.IsCreated) lengths.Dispose();
            if(triangles.IsCreated) triangles.Dispose();
            if(offsets.IsCreated) offsets.Dispose();
            if(edgeOffsets.IsCreated) edgeOffsets.Dispose();
            if(blocks.IsCreated) blocks.Dispose();
            if(lower.IsCreated) lower.Dispose();
            if(palette.IsCreated) palette.Dispose();
            if(vertices.IsCreated) vertices.Dispose();
            if(indices.IsCreated) indices.Dispose();
        }
    }
}
