static class QualityPlan{
    public static int Windows(double seconds)=>seconds switch{<=300=>3,<=900=>5,<=1800=>7,<=3600=>10,<=7200=>15,_=>20};
    public static double[] Samples(double seconds,double len,double[] trials,IEnumerable<double> edges){
        int count=Windows(seconds);
        var starts=Enumerable.Range(0,count).Select(i=>Enumerable.Range(1,7)
            .Select(j=>Math.Clamp((i+j/8d)*seconds/count-len/2,0,seconds-len))
            .OrderByDescending(t=>trials.Min(s=>Math.Abs(s-t))).First()).ToList();
        var boundaries=edges.Order().ToArray();
        int n=Math.Min(3,boundaries.Length);
        for(int i=0;i<n;i++){
            int index=n==1?0:(int)Math.Round(i*(boundaries.Length-1d)/(n-1));
            starts.Add(Math.Clamp(boundaries[index]-len/2,0,seconds-len));
        }
        return starts.Distinct().ToArray();
    }
    public static (double Score,double Offset) Worst(double[] frames,double fps){
        int width=Math.Clamp((int)Math.Round(fps),1,frames.Length);
        double sum=0,min=double.PositiveInfinity;int start=0;
        for(int i=0;i<frames.Length;i++){
            sum+=frames[i];if(i>=width)sum-=frames[i-width];
            if(i>=width-1&&sum<min){min=sum;start=i-width+1;}
        }
        return (min/width,start/fps);
    }
}
