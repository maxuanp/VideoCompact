using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;

record Pending(Options Settings,string[] Paths);
record Past(double Fraction,double Error,double Seconds);
sealed class Library:IDisposable {
    const string dll="winsqlite3.dll";
    [DllImport(dll)] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)]string path,out IntPtr db);
    [DllImport(dll)] static extern int sqlite3_close(IntPtr db);
    [DllImport(dll)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
    [DllImport(dll)] static extern int sqlite3_prepare16_v2(IntPtr db,[MarshalAs(UnmanagedType.LPWStr)]string sql,int len,out IntPtr stmt,IntPtr tail);
    [DllImport(dll)] static extern int sqlite3_bind_text16(IntPtr stmt,int i,[MarshalAs(UnmanagedType.LPWStr)]string text,int length,IntPtr destructor);
    [DllImport(dll)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(dll)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int col);
    [DllImport(dll)] static extern int sqlite3_finalize(IntPtr stmt);
    IntPtr handle;
    readonly object mutex=new();
    public const string Name="VideoCompact.sqlite3";
    public Library(string path){
        try{
            Check(sqlite3_open16(Path.Combine(path,Name),out handle));
            Query("PRAGMA busy_timeout=5000");
            Query("PRAGMA journal_mode=WAL");
            Query("CREATE TABLE IF NOT EXISTS records(bucket TEXT,k TEXT,value TEXT,PRIMARY KEY(bucket,k))");
        }catch{Dispose();throw;}
    }
    void Check(int n){
        if(n!=0)throw new IOException("SQLite "+n+"  "+(handle==IntPtr.Zero?"数据库不可用":Marshal.PtrToStringUni(sqlite3_errmsg16(handle))));
    }
    List<string> Query(string sql,params string[] args){
        lock(mutex){
            Check(sqlite3_prepare16_v2(handle,sql,-1,out var stmt,IntPtr.Zero));
            try{
                for(int i=0;i<args.Length;i++)Check(sqlite3_bind_text16(stmt,i+1,args[i],-1,new IntPtr(-1)));
                List<string> list=[];
                int rc;
                while((rc=sqlite3_step(stmt))==100)list.Add(Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0)));
                if(rc!=101)Check(rc);
                return list;
            }finally{sqlite3_finalize(stmt);}
        }
    }
    public void Set<T>(string bucket,string key,T value)=>Query("INSERT OR REPLACE INTO records VALUES(?,?,?)",bucket,key,JsonSerializer.Serialize(value));
    public void Remove(string bucket,string key)=>Query("DELETE FROM records WHERE bucket=? AND k=?",bucket,key);
    public T Get<T>(string bucket,string key){
        var raw=Query("SELECT value FROM records WHERE bucket=? AND k=?",bucket,key).FirstOrDefault();
        return raw==null?default:JsonSerializer.Deserialize<T>(raw);
    }
    public List<T> All<T>(string bucket,int n=int.MaxValue)=>Query("SELECT value FROM records WHERE bucket=? ORDER BY rowid DESC LIMIT ?",bucket,n.ToString()).Select(x=>JsonSerializer.Deserialize<T>(x)).ToList();
    public static Pending Restore(string output,bool failed){
        if(!File.Exists(Path.Combine(output,Name)))return null;
        using var db=new Library(output);
        var state=db.Get<Pending>("queue",failed?"failedBatch":"latest");
        if(state==null)return null;
        var done=db.All<string>("done:"+state.Settings.BatchId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var errors=db.All<string>("errors:"+state.Settings.BatchId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resolved=db.All<string>("resolved:"+state.Settings.BatchId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return state with{Paths=state.Paths.Where(p=>failed?errors.Contains(p)&&!resolved.Contains(p):!done.Contains(p)&&!errors.Contains(p)).ToArray()};
    }
    public void Dispose(){if(handle!=IntPtr.Zero){sqlite3_close(handle);handle=IntPtr.Zero;}}
}
