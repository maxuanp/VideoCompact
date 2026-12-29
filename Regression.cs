static class Regression{
    public static int Run(){
        string root=Directory.CreateTempSubdirectory("VideoCompact-tests-").FullName;
        int count=0;
        void Expect(bool ok,string name){
            if(!ok)throw new InvalidDataException(name);
            count++;Console.WriteLine("PASS "+name);
        }
        try{
            Expect(QualityPlan.Windows(300)==3&&QualityPlan.Windows(7201)==20,"sample counts");
            double[] starts=QualityPlan.Samples(9000,4,[3,10,30],[100,200,300,400,500]);
            Expect(starts.All(t=>t>=0&&t<=8996)&&starts.Contains(498),"late scene boundary");
            var worst=QualityPlan.Worst([99,99,80,60,99],2);
            Expect(worst.Score==70&&worst.Offset==1,"rolling quality");
            using(var abort=new WorkSwitch(default))
            using(var keep=new WorkSwitch(default)){
                abort.Toggle();Expect(abort.Paused&&!keep.Paused,"isolated pause");
                abort.Toggle();abort.Wait();Expect(!abort.Paused,"single resume");
                abort.Cancel();keep.Wait();Expect(!keep.Token.IsCancellationRequested&&abort.Token.IsCancellationRequested,"isolated cancel");
            }
            var budget=new DiskBudget(()=>100,20);
            using(var lease=budget.Reserve(60,default)){
                using var cts=new CancellationTokenSource(50);
                try{using var second=budget.Reserve(21,cts.Token);throw new Exception("overbooked");}
                catch(OperationCanceledException){Expect(true,"cancel reservation");}
            }
            using(var lease=budget.Reserve(80,default))Expect(true,"release reservation");
            try{using var lease=budget.Reserve(81,default);throw new Exception("floor ignored");}
            catch(DriveNotFoundException){Expect(true,"space floor");}
            string a=Path.Combine(root,"demo(1).mp4"),b=Path.Combine(root,"demo（1）.mp4");
            File.WriteAllBytes(a,[1,2,3,4]);File.WriteAllBytes(b,[1,2,3]);
            var original=new FileInfo(a);var copy=new FileInfo(b);
            var item=new Item(a,4,Target:b,Size:3,SourceTicks:original.LastWriteTimeUtc.Ticks,TargetTicks:copy.LastWriteTimeUtc.Ticks);
            Expect(Integrity.Inspect(item).State=="待复核"&&!Integrity.Counted(item),"unverified names");
            string Hash(string path)=>Integrity.Digest(path,default,()=>{});
            var d=new Decision("",25,"",.75,"hevc_nvenc",98,.99,null,[],Final:new(98,94,.99,0,40,"CPU",true,""));
            var proof=item with{Choice=d,TargetHash=Hash(b),SourceHash=Hash(a),State="已生成"};
            Expect(Integrity.Counted(Integrity.Inspect(proof)),"validated output");
            var totals=new Totals();totals.Adjust(proof,1);totals.Adjust(item,1);
            Expect(totals.Verified==1&&totals.Delta==1,"savings require proof");
            var saved=copy.LastWriteTimeUtc;
            File.WriteAllBytes(b,[2,2,3]);File.SetLastWriteTimeUtc(b,saved);
            Expect(Engine.CopyMatches(proof)&&Hash(b)!=proof.TargetHash,"same size tampering");
            File.AppendAllText(a,"x");
            Expect(Integrity.Inspect(proof).State=="原片已变化","changed source");
            Options options=new(root,root,"auto",0,95,20,true,Container.Original,BatchId:"alpha");
            using(var db=new Library(root)){
                db.Set("queue","latest",new Pending(options,[a,b]));
                db.StartBatch(new(options with{BatchId="beta"},[b]));
                db.FinishItem("alpha",new(a,4,State:"失败"));
                db.FinishItem("alpha",new(a,4,State:"跳过"));
            }
            Expect(Library.Available(root,false).Count==2,"legacy and new queues");
            Expect(Library.Available(root,true).Single().Paths.Single()==a,"skip is not success");
            using(var db=new Library(root))db.FinishItem("alpha",proof);
            Expect(Library.Available(root,true).Count==0,"resolved retry");
            var engine=new Engine(options,_=>{},(_,_,_)=>{},default,new(true));
            Expect(engine.Scan().Count==2,"distinct filenames");
            Console.WriteLine($"{count} checks passed");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        finally{
            foreach(string file in Directory.EnumerateFiles(root))File.Delete(file);
            Directory.Delete(root);
        }
    }
}
