sealed partial class Library{
    void Atomic(Action work){
        lock(mutex){
            Query("BEGIN IMMEDIATE");
            try{work();Query("COMMIT");}
            catch{Query("ROLLBACK");throw;}
        }
    }
    public void StartBatch(Pending batch){
        Atomic(()=>{
            foreach(string name in new[]{"latest","failedBatch"}){
                var legacy=Get<Pending>("queue",name);
                if(legacy?.Settings.BatchId is string id&&Get<Pending>("batches",id)==null)Set("batches",id,legacy);
            }
            if(Get<Pending>("batches",batch.Settings.BatchId)==null)Set("batches",batch.Settings.BatchId,batch);
            Set("queue","latest",batch);
        });
    }
    public void FinishItem(string id,Item it){
        Atomic(()=>{
            string path=it.Path;
            if(Integrity.Counted(it)||Get<Item>("history",path) is not {Size:>0} old||!Engine.CopyMatches(old))
                Set("history",path,it);
            if(it.State is "失败" or "验收未过" or "待复核" or "副本异常" or "原片已变化"){
                Set("errors:"+id,path,path);
                Remove("resolved:"+id,path);
                return;
            }
            Set("done:"+id,path,path);
            if(it.State is "已生成" or "已验证" or "试压通过"){
                Remove("errors:"+id,path);
                Set("resolved:"+id,path,path);
            }
        });
    }
    public static List<Pending> Available(string output,bool failed){
        if(!File.Exists(Path.Combine(output,Name)))return [];
        using var db=new Library(output);
        var batches=db.All<Pending>("batches");
        var old=db.Get<Pending>("queue",failed?"failedBatch":"latest");
        if(old!=null)batches.Add(old);
        var result=new List<Pending>();
        foreach(var batch in batches.DistinctBy(b=>b.Settings.BatchId)){
            var id=batch.Settings.BatchId;
            var done=db.All<string>("done:"+id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var errors=db.All<string>("errors:"+id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var resolved=db.All<string>("resolved:"+id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var paths=batch.Paths.Where(p=>failed?errors.Contains(p)&&!resolved.Contains(p):!done.Contains(p)&&!errors.Contains(p)).ToArray();
            if(paths.Length>0)result.Add(batch with{Paths=paths});
        }
        return result;
    }
}
