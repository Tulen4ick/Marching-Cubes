using System;
using UnityEngine;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Jobs;
using Unity.Burst;

namespace McLab
{
    // 04. Each noise projection depends on only two coordinates. Preserve summation order.
    internal sealed class ProjectedField : IDisposable
    {
        NativeArray<float> maps, height, power;
        public void Fill(Field f,int stage)
        {
            Settings s=f.S;
            int w=f.W, area=w*w;
            bool noisy=s.shape==Shape.Terrain || s.shape==Shape.Planet;
            int count=noisy ? s.octaves : 0;
            if(!maps.IsCreated)
            {
                maps=new NativeArray<float>(math.max(1,6*count*area),Allocator.Persistent);
                height=new NativeArray<float>(w,Allocator.Persistent);
                power=new NativeArray<float>(math.max(1,count),Allocator.Persistent);
            }
            for(int y=0;y<w;y++)
                height[y]=Field.Height(y*f.Step-s.size*.5f+s.origin.y,s);
            for(int k=0;k<count;k++)
            {
                float scale=Mathf.Pow(s.lacunarity,k);
                power[k]=Mathf.Pow(s.persistence,k);
                for(int b=0;b<w;b++)
                for(int a=0;a<w;a++)
                {
                    Vector3 u=((Vector3)f.Point(a,a,a)+s.origin)*s.frequency*scale+new Vector3(1000,8770,2938);
                    Vector3 v=((Vector3)f.Point(b,b,b)+s.origin)*s.frequency*scale+new Vector3(1000,8770,2938);
                    int i=k*6*area+b*w+a;
                    maps[i]=Mathf.PerlinNoise(u.x,v.y);
                    maps[i+area]=Mathf.PerlinNoise(v.y,u.x);
                    maps[i+2*area]=Mathf.PerlinNoise(u.y,v.z);
                    maps[i+3*area]=Mathf.PerlinNoise(v.z,u.y);
                    maps[i+4*area]=Mathf.PerlinNoise(u.x,v.z);
                    maps[i+5*area]=Mathf.PerlinNoise(v.z,u.x);
                }
            }
            var job=new DensityJob {W=w,Step=f.Step,S=s,Maps=maps,Heights=height,
                Powers=power,Count=count,Values=f.Data};
            if(stage>=7) job.Schedule(f.Length,256).Complete();
            else if(stage==6) job.Run(f.Length);
            else for(int z=0;z<w;z++) for(int y=0;y<w;y++) for(int x=0;x<w;x++)
                f.Put(x,y,z,job.At(x,y,z));
        }
        public void Dispose()
        {
            if(maps.IsCreated) maps.Dispose();
            if(height.IsCreated) height.Dispose();
            if(power.IsCreated) power.Dispose();
        }
    }

    [BurstCompile(FloatMode=FloatMode.Strict)]
    internal struct DensityJob : IJobParallelFor
    {
        public Settings S;
        public int W,Count;
        public float Step;
        [ReadOnly] public NativeArray<float> Maps,Heights,Powers;
        [WriteOnly] public NativeArray<float> Values;

        public float At(int x,int y,int z)
        {
            float3 p=new float3(x,y,z)*Step-S.size*.5f+(float3)S.origin;
            if(S.shape==Shape.Empty) return 1f;
            if(S.shape==Shape.Plane) return p.y-.03125f*S.size+.001f;
            if(S.shape==Shape.Sphere) return math.length(p)-.347f*S.size;
            float v=Heights[y];
            if(S.shape==Shape.Planet)
            {
                float r=math.length(p);
                v=r-math.exp(-(r-S.floor))+math.exp(r-S.ceiling);
            }
            int area=W*W;
            for(int k=0;k<Count;k++)
            {
                int a=6*k*area+x+W*y, b=(6*k+2)*area+y+W*z, c=(6*k+4)*area+x+W*z;
                float sum=Maps[a]+Maps[a+area]+Maps[b]+Maps[b+area]+Maps[c]+Maps[c+area];
                v+=((sum/6f)*2f-1)*S.amplitude*Powers[k];
            }
            return v;
        }
        public void Execute(int i) => Values[i]=At(i%W,i/W%W,i/(W*W));
    }
}
