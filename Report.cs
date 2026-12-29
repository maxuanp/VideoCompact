using System.Data;
using System.IO.Compression;
using System.Xml;
using System.Globalization;
partial class MainWindow{
    void ExportReport(){
        if(table.DefaultView.Count==0){status.Text="筛选后没有可导出的记录";return;}
        using var dialog=new SaveFileDialog{Filter="Excel 工作簿|*.xlsx",FileName=$"压缩记录-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx",DefaultExt="xlsx"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string tmp=dialog.FileName+"."+Guid.NewGuid().ToString("N");
        try{
            if(!Path.GetExtension(dialog.FileName).Equals(".xlsx",StringComparison.OrdinalIgnoreCase))throw new IOException("请使用 .xlsx 扩展名");
            grid.EndEdit();WriteReport(tmp);File.Move(tmp,dialog.FileName,true);
            status.Text=$"已导出筛选结果 {table.DefaultView.Count} 条，包含完整路径";
        }catch(Exception ex){status.Text="导出失败  "+ex.Message;}
        finally{try{File.Delete(tmp);}catch{}}
    }
    void WriteReport(string path){
        using var archive=ZipFile.Open(path,ZipArchiveMode.Create);
        void Part(string name,string xml){
            using var w=new StreamWriter(archive.CreateEntry(name).Open());w.Write(xml);
        }
        const string ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string pkg="http://schemas.openxmlformats.org/package/2006/relationships";
        Part("[Content_Types].xml","""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""");
        Part("_rels/.rels",$"""<Relationships xmlns="{pkg}"><Relationship Id="rId1" Type="{rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        Part("xl/workbook.xml",$"""<workbook xmlns="{ns}" xmlns:r="{rel}"><sheets><sheet name="压缩记录" sheetId="1" r:id="rId1"/></sheets></workbook>""");
        Part("xl/_rels/workbook.xml.rels",$"""<Relationships xmlns="{pkg}"><Relationship Id="rId1" Type="{rel}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");
        using var x=XmlWriter.Create(archive.CreateEntry("xl/worksheets/sheet1.xml").Open(),new(){CloseOutput=true});
        void Begin(string tag)=>x.WriteStartElement(tag,ns);
        void End()=>x.WriteEndElement();
        void Attr(string key,string value)=>x.WriteAttributeString(key,value);
        void Cell(object value){
            Begin("c");
            if(value is double d&&double.IsFinite(d))x.WriteElementString("v",ns,d.ToString("R",CultureInfo.InvariantCulture));
            else if(value!=null&&value!=DBNull.Value){
                Attr("t","inlineStr");Begin("is");
                string s=new(value.ToString().Where(c=>XmlConvert.IsXmlChar(c)||char.IsSurrogate(c)).Take(32767).ToArray());
                if(s.Length>0&&char.IsHighSurrogate(s[^1]))s=s[..^1];
                x.WriteElementString("t",ns,s);End();
            }
            End();
        }
        string[] fields=table.Columns.Cast<DataColumn>().Select(c=>c.ColumnName).ToArray();
        string[] extra=["副本路径","处理详情","编码 CQ","成品评分后端","复核备注","最差一秒 VMAF","位置 秒","低于目标帧 %","可计入差额"];
        bool Size(string f)=>f is "原片" or "预计副本" or "预计变化" or "实际副本" or "实际变化";
        Begin("worksheet");Begin("sheetViews");Begin("sheetView");Attr("workbookViewId","0");Begin("pane");Attr("xSplit","2");Attr("ySplit","1");Attr("topLeftCell","C2");Attr("activePane","bottomRight");Attr("state","frozen");End();End();End();
        Begin("cols");int i=0;
        foreach(var f in fields.Concat(extra)){
            Begin("col");Attr("min",(++i).ToString());Attr("max",i.ToString());Attr("width",f is "文件" or "路径" or "副本路径" or "处理详情" or "复核备注"?"48":"18");Attr("customWidth","1");End();
        }
        End();Begin("sheetData");Begin("row");
        foreach(var f in fields.Concat(extra))Cell(Size(f)?f+(f.EndsWith("变化")?" MB (+节省)":" MB"):f.EndsWith("幅度")?f+" %":f=="CQ"?"试压 CQ":f);
        End();
        foreach(DataRowView r in table.DefaultView){
            Begin("row");
            foreach(var f in fields)Cell(f=="XPSNR Y"&&r[f] is double xps&&xps>=999?"∞":Size(f)&&r[f] is double n?Math.Round(n/1e6,3):f=="选"?((bool)r[f]?"是":"否"):r[f]);
            var it=rows[(string)r["路径"]];var d=it.Choice;
            Cell(it.Target);Cell(it.Detail);Cell(d?.Final==null?null:d.SceneQ!=null?d.SceneQ:(double)d.Cq);Cell(d?.Final?.Backend);Cell(d?.Final?.Notes);
            var audit=d?.Final;
            Cell(audit?.WorstSecond);Cell(audit?.WorstTime);Cell(audit?.LowPercent);
            Cell(Integrity.Counted(it)?"是":"否");End();
        }
        End();Begin("autoFilter");Attr("ref",$"A1:A{(char)('A'+i-27)}{table.DefaultView.Count+1}");End();End();
    }
}
