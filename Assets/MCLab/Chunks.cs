using System;
using UnityEngine;
using Unity.Mathematics;

namespace McLab
{
    // 10. Chunks share density samples and one scratch arena. Geometry stays in root space.
    internal sealed class Chunks : IDisposable
    {
        sealed class Part
        {
            public int3 Start;
            public float Min,Max;
            public bool Dirty=true,RangeDirty=true;
            public Mesh Mesh;
            public GameObject Child;
            public int Vertices,Indices;
        }
        readonly Part[] parts;
        readonly MeshFilter parent;
        readonly int side;
        readonly Material material;
        int totalIndices;
        public Chunks(MeshFilter root,int n,int block)
        {
            parent=root;
            material=root.GetComponent<MeshRenderer>().sharedMaterial;
            side=block;
            int k=n/block;
            parts=new Part[k*k*k];
            int i=0;
            for(int z=0;z<n;z+=block)
            for(int y=0;y<n;y+=block)
            for(int x=0;x<n;x+=block)
                parts[i++]=new Part{Start=new int3(x,y,z)};
        }
        public void Mark(int3 lo,int3 hi)
        {
            foreach(var p in parts)
            {
                // One extra sample in each direction feeds central-difference normals.
                if(math.any(p.Start>hi+1) || math.any(p.Start+side<lo-1)) continue;
                p.Dirty=p.RangeDirty=true;
            }
        }
        void Range(Part p,Field f)
        {
            float min=float.PositiveInfinity,max=float.NegativeInfinity;
            int3 a=p.Start;
            for(int z=a.z;z<=a.z+side;z++)
            for(int y=a.y;y<=a.y+side;y++)
            {
                int start=f.At(a.x,y,z);
                for(int i=start;i<=start+side;i++)
                {
                    float d=f.Data[i];
                    min=math.min(min,d); max=math.max(max,d);
                }
            }
            p.Min=min;p.Max=max;p.RangeDirty=false;
        }
        public Sample Build(Field f,NativeMesher worker,float iso,bool force,int budget)
        {
            Sample sum=default;
            foreach(var p in parts)
            {
                if(!force && !p.Dirty) continue;
                if(p.RangeDirty) Range(p,f);
                int otherIndices=totalIndices-p.Indices;
                if(p.Min<iso && iso<=p.Max)
                {
                    if(!p.Mesh)
                    {
                        p.Child=new GameObject("MC chunk");
                        p.Child.layer=parent.gameObject.layer;
                        p.Child.transform.SetParent(parent.transform,false);
                        p.Child.AddComponent<MeshRenderer>().sharedMaterial=material;
                        p.Mesh=Output.Create(p.Child.AddComponent<MeshFilter>());
                    }
                    var b=worker.Build(f,p.Start,side,iso,p.Mesh,10,budget-otherIndices);
                    p.Indices=b.indices;p.Vertices=b.vertices;sum.Add(b);
                }
                else
                {
                    if(p.Mesh && p.Indices!=0) p.Mesh.Clear();
                    p.Indices=p.Vertices=0;
                }
                totalIndices=otherIndices+p.Indices;
                p.Dirty=false;
            }
            sum.indices=totalIndices;sum.vertices=0;
            foreach(var p in parts) sum.vertices+=p.Vertices;
            return sum;
        }
        public void Dispose()
        {
            foreach(var p in parts)
            {
                if(p.Child) p.Child.SetActive(false);
                Output.Release(p.Mesh); Output.Release(p.Child);
            }
        }
    }
}
