using System.Collections.Concurrent;
using System.Diagnostics;

sealed class WorkSwitch(CancellationToken global):IDisposable{
    readonly CancellationTokenSource cancellation=CancellationTokenSource.CreateLinkedTokenSource(global);
    readonly ManualResetEventSlim gate=new(true);
    bool closed;
    public CancellationToken Token=>cancellation.Token;
    public bool Paused=>!gate.IsSet;
    public void Wait()=>gate.Wait(Token);
    public void Toggle(){
        lock(this){if(closed)return;if(gate.IsSet)gate.Reset();else gate.Set();}
    }
    public void Cancel(){lock(this){if(!closed)cancellation.Cancel();}}
    public void Dispose(){lock(this){closed=true;gate.Dispose();cancellation.Dispose();}}
}

sealed class DiskBudget(Func<long> free,long floor){
    readonly object mutex=new();
    long held;
    public IDisposable Reserve(long amount,CancellationToken token){
        lock(mutex){
            while(true){
                token.ThrowIfCancellationRequested();
                if(free()-floor-held>=amount){held+=amount;return new Ticket(this,amount);}
                if(held==0)throw new DriveNotFoundException("可用空间不足，已暂停发放新任务。请腾出空间后恢复队列。");
                Monitor.Wait(mutex,250);
            }
        }
    }
    sealed class Ticket(DiskBudget owner,long amount):IDisposable{
        int disposed;
        public void Dispose(){
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            lock(owner.mutex){owner.held-=amount;Monitor.PulseAll(owner.mutex);}
        }
    }
}
partial class Engine{
    readonly ConcurrentDictionary<string,WorkSwitch> running=new(StringComparer.OrdinalIgnoreCase);
    readonly AsyncLocal<WorkSwitch> localJob=new();
    CancellationToken token=>localJob.Value?.Token??batchToken;
    public WorkSwitch Running(string path)=>running.GetValueOrDefault(path);
    public int Interrupted=>interrupted;
    int interrupted;

    void RunPipeline(List<FileInfo> files,Action<int> consume,CancellationTokenSource stop){
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        using var ready=new BlockingCollection<int>(Math.Max(1,opt.Workers));
        var watch=Stopwatch.StartNew();
        int hits=0;
        void Produce(){
            try{
                for(int i=0;i<files.Count;i++){
                    linked.Token.ThrowIfCancellationRequested();Check();
                    var f=files[i];
                    if(cfg.Disk&&i>0)Prefetch(f);
                    if(!opt.ForceTrial&&f.Exists&&Under(f.FullName,root)&&IsMedia(f.FullName)&&!f.Attributes.HasFlag(FileAttributes.ReparsePoint)){
                        try{
                            var key=Identity(f)+"|"+opt.Audio;
                            if(db.Get<Video>("probe",key)!=null)hits++;
                            else db.Set("probe",key,Probe(f.FullName));
                        }catch(Exception e)when(e is not OperationCanceledException){log("预分析未完成，将在处理时重试  "+f.Name);}
                    }
                    ready.Add(i,linked.Token);
                }
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            finally{ready.CompleteAdding();}
        }
        void Worker(int slot){
            try{
                while(!ready.IsCompleted&&!stop.IsCancellationRequested){
                    Check();
                    if(slot>0&&((events!=null&&!events.Extra())||DiskBusy())){
                        linked.Token.WaitHandle.WaitOne(300);continue;
                    }
                    if(ready.TryTake(out int index,250,linked.Token))consume(index);
                }
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch{stop.Cancel();throw;}
        }
        try{
            Task.WhenAll(Enumerable.Range(0,opt.Workers).Select(i=>Task.Run(()=>Worker(i))).Append(Task.Run(Produce))).GetAwaiter().GetResult();
        }finally{
            Task.WhenAll(warmers).GetAwaiter().GetResult();
            log($"预分析缓存命中 {hits}/{files.Count}，流水线用时 {watch.Elapsed.TotalSeconds:F1} 秒");
        }
    }
}
