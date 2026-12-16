using System;
using System.IO;
using System.Globalization;
using System.Linq;
using UnityEngine;
using Unity.Burst;

namespace McLab
{
    internal static class Reports
    {
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static string Number(double d)=>double.IsNaN(d)||double.IsInfinity(d)?"NA":d.ToString("0.######",Inv);
        static string Bytes(long n)=>n<0?"NA":n.ToString(Inv);
        static string Time(double t)=>t>0?Number(t):"NA";
        static string Summary(string folder)=>Path.Combine(folder,"summary.csv");
        public static void Start(string folder,McSurface surface,McBenchmark b)
        {
            File.WriteAllText(Summary(folder),
                "case,stage,scenario,N,input_hash,final_hash,frames,mc_ms,setup_ms,apply_ms,total_ms,median_total_ms,p95_total_ms,p99_total_ms,sd_total_ms,wait_ms,cells_s,main_ms,gpu_ms,gpu_samples,gc_bytes_frame,collections0,peak_ram_MiB,peak_gfx_MiB,peak_mesh_MiB,fps,low1_fps,p99_frame_ms,processed,active,vertices,triangles,rebuilt\n");
            File.WriteAllText(Path.Combine(folder,"config.json"),"{\"surface\":"+JsonUtility.ToJson(surface)+
                ",\"benchmark\":"+JsonUtility.ToJson(b)+"}");
            File.WriteAllLines(Path.Combine(folder,"system.txt"),new[]{
                Application.unityVersion,SystemInfo.operatingSystem,SystemInfo.processorType,
                SystemInfo.graphicsDeviceName,SystemInfo.graphicsDeviceType.ToString(),
                "RAM MiB "+SystemInfo.systemMemorySize,"VRAM capacity MiB "+SystemInfo.graphicsMemorySize,
                "Development "+Debug.isDebugBuild,"Editor "+Application.isEditor,
                "Burst enabled "+BurstCompiler.IsEnabled,"Frame Timing "+FrameTimingManager.IsFeatureEnabled(),
                "Resolution "+Screen.width+"x"+Screen.height,"VSync "+QualitySettings.vSyncCount,
                "Target FPS "+Application.targetFrameRate,"Workers "+Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount
            });
        }
        public static void Error(string folder,string key,Exception ex)=>
            File.AppendAllText(Path.Combine(folder,"errors.txt"),key+" "+ex+"\n");
        public static void Save(string folder,string key,int n,Stage mode,McBenchmark.Test scenario,
            uint hash,uint final,Reading[] data,int count,int collections)
        {
            var a=data.Take(count).ToArray();
            using(var w=new StreamWriter(Path.Combine(folder,key+".csv")))
            {
                w.WriteLine("iteration,mc_ms,setup_ms,apply_ms,total_ms,wait_ms,frame_ms,main_ms,gpu_ms,gc_bytes,ram_bytes,gfx_bytes,mesh_bytes,processed,active,vertices,triangles,rebuilt");
                for(int i=0;i<a.Length;i++)
                {
                    var r=a[i]; var b=r.sample;
                    w.WriteLine(string.Join(",",i,Number(b.algorithm),Number(b.field),Number(b.apply),
                        Number(b.total),Number(b.wait),Number(r.ms),Time(r.cpu),Time(r.gpu),
                        Bytes(r.gc),Bytes(r.ram),Bytes(r.gfx),Bytes(r.mesh),b.cells,b.active,b.vertices,b.indices/3,b.rebuilt));
                }
            }
            double Avg(Func<Reading,double> f)=>a.Average(f);
            string Valid(Func<Reading,double> f,bool positive)=>Number(a.Select(f)
                .Where(x=>positive?x>0:x>=0).DefaultIfEmpty(double.NaN).Average());
            string Peak(Func<Reading,long> f)=>Number(a.Select(f).Where(x=>x>=0)
                .Select(x=>x/1048576d).DefaultIfEmpty(double.NaN).Max());
            double[] frames=a.Select(x=>x.ms).OrderBy(x=>x).ToArray();
            double[] totals=a.Select(x=>x.sample.total).OrderBy(x=>x).ToArray();
            double Percent(double[] v,double p)=>v[(int)Math.Ceiling(p*count)-1];
            double avg=totals.Average(),mc=Avg(x=>x.sample.algorithm);
            double sd=Math.Sqrt(totals.Average(x=>(x-avg)*(x-avg)));
            double cells=Avg(x=>x.sample.cells);
            double median=(totals[(count-1)/2]+totals[count/2])*.5;
            string low=count<1000?"NA":Number(1000/frames.Skip(count-(int)Math.Ceiling(count*.01)).Average());
            File.AppendAllText(Summary(folder),string.Join(",",key,mode,scenario,n,hash.ToString("X8"),
                final.ToString("X8"),count,Number(mc),Number(Avg(x=>x.sample.field)),
                Number(Avg(x=>x.sample.apply)),Number(avg),Number(median),Number(Percent(totals,.95)),
                Number(Percent(totals,.99)),Number(sd),Number(Avg(x=>x.sample.wait)),
                mc>0?Number(cells*1000/mc):"NA",Valid(x=>x.cpu,true),Valid(x=>x.gpu,true),
                a.Count(x=>x.gpu>0),Valid(x=>x.gc,false),collections,Peak(x=>x.ram),Peak(x=>x.gfx),
                Peak(x=>x.mesh),Number(1000/frames.Average()),low,Number(Percent(frames,.99)),
                Number(cells),Number(Avg(x=>x.sample.active)),Number(Avg(x=>x.sample.vertices)),
                Number(Avg(x=>x.sample.indices/3d)),Number(Avg(x=>x.sample.rebuilt)))+"\n");
        }
    }
}
