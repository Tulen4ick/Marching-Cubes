using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using T = MarchingCubesTables;
using Clock = System.Diagnostics.Stopwatch;

namespace McLab
{
    internal struct Sample
    {
        public double field, algorithm, apply, total, wait;
        public int cells,active,vertices,indices,rebuilt;
        public static double Since(long start) => (Clock.GetTimestamp()-start)*1000.0/Clock.Frequency;
        public void Add(Sample b)
        {
            algorithm+=b.algorithm; apply+=b.apply; wait+=b.wait;
            cells+=b.cells; active+=b.active; rebuilt+=b.rebuilt;
            vertices+=b.vertices; indices+=b.indices;
        }
    }

    internal static class Output
    {
        public static Mesh Create(MeshFilter target)
        {
            var mesh=new Mesh {name="MC Lab",indexFormat=IndexFormat.UInt32};
            mesh.MarkDynamic();
            target.sharedMesh=mesh;
            return mesh;
        }
        public static void Release(UnityEngine.Object o)
        {
            if(!o) return;
            if(Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }
    }

    // 01. Adapted from IsofieldGenerator. Keep the two per-cell allocations in S01.
    internal sealed class Managed : IDisposable
    {
        Mesh mesh;
        List<Vector3> positions;
        List<Color> colors;
        List<int> indices;
        readonly float[] values=new float[8];
        readonly Vector3[] hits=new Vector3[12];

        public Sample Build(Field f,MeshFilter target,float iso,Gradient palette,bool reuse,int limit)
        {
            var result=new Sample {field=0,cells=f.N*f.N*f.N,rebuilt=1};
            long start=Clock.GetTimestamp();
            if(!reuse || !mesh)
            {
                Output.Release(mesh);
                mesh=Output.Create(target);
                positions=new List<Vector3>(); colors=new List<Color>(); indices=new List<int>();
            }
            // 03. Clear counts but retain capacity. Only one thread uses these two scratch arrays.
            else {positions.Clear(); colors.Clear(); indices.Clear();}
            for(int x=0;x<f.N;x++)
            for(int y=0;y<f.N;y++)
            for(int z=0;z<f.N;z++)
            {
                Vector3 p=f.Point(x,y,z);
                float[] d=reuse ? values : new float[8];
                for(int j=0;j<8;j++)
                {
                    Vector3 a=T.vertexTable[j];
                    d[j]=f.Grid[x+(int)a.x,y+(int)a.y,z+(int)a.z];
                }
                Vector3[] points=reuse ? hits : new Vector3[12];
                int mask=0;
                for(int j=0;j<8;j++) if(d[j]<iso) mask|=T.pow2[j];
                int edges=T.edgeTable[mask];
                if(edges==0) continue;
                result.active++;
                for(int j=0;j<12;j++)
                    if((edges&T.pow2[j])!=0)
                        points[j]=Interpolate(T.edgePairs[j,0],T.edgePairs[j,1],d,p,iso,f.Step);
                for(int j=0;T.triTable[mask,j]!=-1;j++)
                {
                    if(indices.Count>=limit) throw new InvalidOperationException("Index budget exceeded.");
                    Vector3 v=points[T.triTable[mask,j]];
                    indices.Add(positions.Count); positions.Add(v);
                    colors.Add(palette.Evaluate(Mathf.InverseLerp(-f.S.size*.5f,f.S.size*.5f,v.y)));
                }
            }
            result.algorithm=Sample.Since(start);
            start=Clock.GetTimestamp();
            if(reuse)
            {
                mesh.Clear();
                mesh.SetVertices(positions); mesh.SetColors(colors);
                mesh.SetTriangles(indices,0);
            }
            else
            {
                mesh.vertices=positions.ToArray(); mesh.triangles=indices.ToArray();
                mesh.colors=colors.ToArray();
            }
            mesh.RecalculateNormals();
            result.apply=Sample.Since(start);
            result.vertices=positions.Count; result.indices=indices.Count;
            return result;
        }

        static Vector3 Interpolate(int i,int j,float[] d,Vector3 p,float iso,float step)
        {
            Vector3 a=T.vertexTable[i], b=T.vertexTable[j];
            float u=d[i], v=d[j];
            if(b.isLessThan(a)) { (a,b)=(b,a); (u,v)=(v,u); }
            Vector3 q=Mathf.Abs(u-v)>1e-5f ? a+(b-a)/(v-u)*(iso-u) : a;
            return q*step+p;
        }
        public void Dispose() => Output.Release(mesh);
    }
}
