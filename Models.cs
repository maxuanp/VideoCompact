global using System.IO;
enum Container { Auto, Mp4, Mkv, Original }
enum Screening { Standard, HighRate, IncludeEfficient }
record Thresholds(int Vmaf,double Ssim,int Save);
record Options(string Source, string Output, string Codec, int Limit, int Quality, int Saving, bool Full, Container Format,bool Audio=false,int Workers=1,Screening Policy=Screening.Standard,double Ssim=.98,Dictionary<string,Thresholds> Overrides=null,bool ForceTrial=false,double P5=90,bool Adaptive=true,bool Scenes=false,bool Prioritize=true,string BatchId=null,Advanced Advanced=null,string[] Front=null);
record Advanced(int Depth=0,int Strategy=0,bool Fast=true,bool Cuda=true,string Cache="",int CacheGB=12,bool Disk=true,bool Retry=true,bool Sleep=true,bool Tray=true,bool HardwareDecode=false);
record Audit(double Mean,double P5,double Ssim,double Cambi,double Xpsnr,string Backend,bool Passed,string Notes,double WorstSecond=0,double WorstTime=0,double LowPercent=0);
record Item(string Path,long Bytes,Video Info=null,Decision Choice=null,string State="待处理",string Target="",long Size=0,string Detail="",long SourceTicks=0,long TargetTicks=0,string SourceHash=null,string TargetHash=null);
record Events(Action<Item> Row,Func<bool> Extra,Action Wait,Action<string,string> Live=null);
record Video(string Codec,int Width,int Height,double Duration,double Rate,double Fps,string Tracks,bool Safe,bool Hdr,string AudioTracks,string[] AudioArgs,bool TenBit=false);
record Decision(string Key,int Cq,string Description,double Ratio,string Codec,double Score,double Ssim,Video Info,double[] Starts,int BestQ=0,long Predicted=0,double VideoMbps=0,string Trace="",int Samples=0,double LowScore=0,string Model="",int Mode=0,long Lower=0,long Upper=0,string Confidence="",int Cuts=0,Audit Final=null,double Cost=0,string SceneQ=null);
