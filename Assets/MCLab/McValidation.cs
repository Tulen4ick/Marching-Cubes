using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using T=MarchingCubesTables;

namespace McLab
{
    // 11. Compare triangles with multiplicity and original winding, regardless of vertex indices.
    [DisallowMultipleComponent]
    public sealed class McValidation : MonoBehaviour
    {
        const float Tol=0.00002f;
        struct Face
        {
            public float3 a,b,c;
            public bool Near(Face v) => math.distance(a,v.a)<=Tol && math.distance(b,v.b)<=Tol && math.distance(c,v.c)<=Tol;
        }
        sealed class Bag
        {
            readonly Dictionary<int3,List<Face>> bins=new Dictionary<int3,List<Face>>();
            int count;
            static int3 Key(Face f)=>(int3)math.floor(f.a/Tol);
            public void Add(Face t)
            {
                var k=Key(t);
                if(!bins.TryGetValue(k,out var l)) bins.Add(k,l=new List<Face>());
                l.Add(t);count++;
            }
            public void Take(Face t)
            {
                int3 k=Key(t);
                for(int z=-1;z<=1;z++) for(int y=-1;y<=1;y++) for(int x=-1;x<=1;x++)
                {
                    if(!bins.TryGetValue(k+new int3(x,y,z),out var l)) continue;
                    for(int i=0;i<l.Count;i++)
                    {
                        if(!l[i].Near(t)) continue;
                        l.RemoveAt(i);count--;return;
                    }
                }
                throw new Exception("Unexpected triangle or changed winding at "+t.a);
            }
            public void Empty(){if(count!=0) throw new Exception("Missing triangles: "+count);}
        }

        static MeshFilter Root()
        {
            var g=new GameObject("Temporary MC validation");
            g.AddComponent<MeshRenderer>().enabled=false;
            return g.AddComponent<MeshFilter>();
        }

        static void Read(MeshFilter root,Bag bag,bool expected,bool smooth)
        {
            var seam=new Dictionary<float3,float3>();
            foreach(var filter in root.GetComponentsInChildren<MeshFilter>())
            {
                var mesh=filter.sharedMesh;
                if(!mesh || mesh.vertexCount==0) continue;
                var v=mesh.vertices;var t=mesh.triangles;var n=mesh.normals;
                if(t.Length%3!=0 || n.Length!=v.Length || mesh.colors.Length!=v.Length)
                    throw new Exception("Invalid index or attribute count");
                for(int i=0;i<v.Length;i++)
                {
                    float3 p=v[i],g=n[i];
                    if(!math.all(math.isfinite(p)) || !math.all(math.isfinite(g))) throw new Exception("Non-finite attribute");
                    if(!smooth) continue;
                    if(seam.TryGetValue(p,out float3 other) && math.distance(g,other)>Tol)
                        throw new Exception("Seam normal mismatch at "+p);
                    seam[p]=g;
                }
                for(int i=0;i<t.Length;i+=3)
                {
                    // Indexing also checks negative and out-of-range references.
                    Face f=new Face{a=v[t[i]],b=v[t[i+1]],c=v[t[i+2]]};
                    if(expected) bag.Add(f);else bag.Take(f);
                }
            }
        }

        static void Compare(MeshFilter a,MeshFilter b,Session left,Session right,Stage stage,bool force)
        {
            if(left.Field.Fingerprint()!=right.Field.Fingerprint()) throw new Exception("Input mismatch");
            left.Build(true);right.Build(force);
            var bag=new Bag();
            Read(a,bag,true,false);Read(b,bag,false,(int)stage>=9);bag.Empty();
        }
        static void Test(Stage mode,Settings s,int n)
        {
            var a=Root();var b=Root();
            try
            {
                var colors=new Gradient();
                using(var l=new Session(a,s,n,Stage.S01Baseline,math.min(8,n),colors,1000000))
                using(var r=new Session(b,s,n,mode,math.min(8,n),colors,1000000))
                {
                    if(n==1)
                    {
                        for(int mask=0;mask<256;mask++)
                        {
                            for(int j=0;j<8;j++)
                            {
                                int3 p=(int3)(float3)T.vertexTable[j];
                                float value=(mask&(1<<j))!=0 ? -1 : 1;
                                l.Field.Put(p.x,p.y,p.z,value);r.Field.Put(p.x,p.y,p.z,value);
                            }
                            l.Mark(0,1);r.Mark(0,1);
                            try{Compare(a,b,l,r,mode,true);}
                            catch(Exception e){throw new Exception("Mask "+mask,e);}
                        }
                        return;
                    }
                    l.Fill(true);r.Fill(false);
                    for(int z=0;z<=n;z++) for(int y=0;y<=n;y++) for(int x=0;x<=n;x++)
                    {
                        float delta=math.abs(l.Field.Get(x,y,z)-r.Field.Get(x,y,z));
                        if(!math.isfinite(delta)||delta>1e-4f) throw new Exception("Field deviation "+delta);
                    }
                    r.Fill(true);
                    Compare(a,b,l,r,mode,true);
                    l.Iso=r.Iso=.05f; Compare(a,b,l,r,mode,false);
                    int3 c=new int3(8,8,8);
                    l.Paint(c,2,1);r.Paint(c,2,1);Compare(a,b,l,r,mode,false);
                    l.Paint(c,2,-1);r.Paint(c,2,-1);Compare(a,b,l,r,mode,false);
                    c=new int3(1,1,1);
                    l.Paint(c,1,-1);r.Paint(c,1,-1);Compare(a,b,l,r,mode,false);
                    l.Iso=r.Iso=-100;Compare(a,b,l,r,mode,false);
                }
            }
            finally
            {
                a.gameObject.SetActive(false); b.gameObject.SetActive(false);
                Output.Release(a.gameObject); Output.Release(b.gameObject);
            }
        }
        [ContextMenu("Validate MC in Play Mode")]
        public void ValidateNow()
        {
            if(!Application.isPlaying) {Debug.LogWarning("Enter Play Mode first.");return;}
            foreach(Stage mode in Enum.GetValues(typeof(Stage)))
            {
                if(mode==Stage.S01Baseline) continue;
                try
                {
                    var s=Settings.Default;
                    Test(mode,s,1);
                    foreach(Shape shape in Enum.GetValues(typeof(Shape)))
                    {
                        s.shape=shape;
                        if(shape==Shape.Planet) {s.floor=0;s.ceiling=4;s.threshold=2.5f;}
                        Test(mode,s,16);
                    }
                }
                catch(Exception e){throw new Exception("Validation failed: "+mode,e);}
            }
            Debug.Log("MC PASS: 256 masks, 5 fields, thresholds and seam edits in every optimized stage.");
        }
    }
}
