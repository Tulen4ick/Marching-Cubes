using System;
using UnityEngine;
using Unity.Collections;
using Unity.Mathematics;

namespace McLab
{
    public enum Shape { Sphere, Plane, Terrain, Empty, Planet }
    [Serializable]
    public struct Settings
    {
        public Shape shape;
        public float size, threshold, frequency, amplitude, lacunarity, persistence, floor, ceiling;
        public int octaves;
        public Vector3 origin;

        public static Settings Default => new Settings {
            size = 8, frequency = .26f, amplitude = 1.4f, lacunarity = 2,
            persistence = .5f, floor = -2, ceiling = 2, octaves = 4
        };

        public void Check()
        {
            if (!(size > 0 && size <= 10000) || !math.isfinite(threshold)
                || !math.all(math.isfinite(new float4(frequency,amplitude,lacunarity,persistence)))
                || !math.all(math.isfinite(new float2(floor,ceiling)))
                || octaves < 0 || octaves > 12 || !math.all(math.isfinite((float3)origin)))
                throw new ArgumentException("Check volume size, threshold, origin and octaves.");
        }
    }

    // 01. N cells need N+1 samples. The test cube is centred at the local origin.
    internal sealed class Field : IDisposable
    {
        public readonly int N, W;
        public readonly float Step;
        public readonly Settings S;
        public float[,,] Grid;
        public NativeArray<float> Data;
        public int Length => W * W * W;
        public int At(int x,int y,int z) => x + W * (y + W*z);
        public float3 Point(int x,int y,int z) => new float3(x,y,z)*Step - S.size*.5f;
        public float Get(int x,int y,int z) => Grid == null ? Data[At(x,y,z)] : Grid[x,y,z];
        public void Put(int x,int y,int z,float value)
        {
            if (Grid == null) Data[At(x,y,z)] = value;
            else Grid[x,y,z] = value;
        }

        public Field(int n, Settings s, bool flat)
        {
            s.Check();
            if(n < 1 || n > 256) throw new ArgumentOutOfRangeException(nameof(n));
            N=n; W=n+1; S=s; Step=s.size/n;
            if(flat) Data=new NativeArray<float>(Length,Allocator.Persistent);
            else Grid=new float[W,W,W];
        }

        public static float Height(float y,Settings s) =>
            y - Mathf.Exp(-(y-s.floor)) + Mathf.Exp(y-s.ceiling);

        public static float Noise(Vector3 p)
        {
            p+=new Vector3(1000,8770,2938);
            float ab=Mathf.PerlinNoise(p.x,p.y), ba=Mathf.PerlinNoise(p.y,p.x);
            float bc=Mathf.PerlinNoise(p.y,p.z), cb=Mathf.PerlinNoise(p.z,p.y);
            float ac=Mathf.PerlinNoise(p.x,p.z), ca=Mathf.PerlinNoise(p.z,p.x);
            return ((ab+ba+bc+cb+ac+ca)/6f)*2f-1;
        }

        public float Reference(Vector3 p)
        {
            if(S.shape==Shape.Empty) return 1f;
            if(S.shape==Shape.Plane) return p.y - .03125f*S.size + .001f;
            if(S.shape==Shape.Sphere) return p.magnitude - .347f*S.size;
            float v=S.shape==Shape.Planet
                ? p.magnitude - Mathf.Exp(-(p.magnitude-S.floor)) + Mathf.Exp(p.magnitude-S.ceiling)
                : Height(p.y,S);
            for(int i=0;i<S.octaves;i++)
                v+=Noise(p*S.frequency*Mathf.Pow(S.lacunarity,i))*S.amplitude*Mathf.Pow(S.persistence,i);
            return v;
        }

        public void ReferenceFill(bool allocate)
        {
            if(allocate) Grid=new float[W,W,W];
            for(int x=0;x<W;x++)
            for(int y=0;y<W;y++)
            for(int z=0;z<W;z++)
                Put(x,y,z,Reference((Vector3)Point(x,y,z)+S.origin));
        }

        // Hash in the same order for rectangular and flat storage.
        public uint Fingerprint()
        {
            uint hash=2166136261u;
            for(int z=0;z<W;z++)
            for(int y=0;y<W;y++)
            for(int x=0;x<W;x++)
            {
                float v=Get(x,y,z);
                if(!math.isfinite(v)) throw new ArithmeticException("Non-finite density.");
                hash=unchecked((hash^math.asuint(v))*16777619u);
            }
            return hash;
        }
        public void Dispose(){ if(Data.IsCreated) Data.Dispose(); Grid=null; }
    }
}
