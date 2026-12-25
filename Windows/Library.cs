using System.Text.Json;
using System.Text.RegularExpressions;
namespace Gapless;
record Track(string Path, string Title, string Artist, string Album, uint Disc, uint Number,
    int Bits, int Hz, int Channels, int Rate, long Size, double Seconds, long Modified, double? Gain) {
    public string Format => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string Technical => string.Join("   ·   ", new[]{Format, Bits>0?$"{Bits}-bit":null,
        Hz>0?$"{Hz/1000.0:0.###} kHz":null, Format is "FLAC" or "WAV" or "AIFF" or "ALAC" ? "Lossless":null}.Where(x=>x!=null));
    public string Details => string.Join("   ·   ",new[]{Rate>0?$"{Rate:N0} kbps":null,Channels switch {1=>"Mono",2=>"Stereo",>2=>$"{Channels} ch",_=>null},$"{Size/1048576.0:F1} MB"}.Where(x=>x!=null));
    public string ListLabel => Title+"  •  "+Artist;
    public string Caption => Artist+"   ·   "+Album;
    public override string ToString() => Title+"  —  "+Artist;
    public static Track Read(FileInfo f) {
        var basic = new Track(f.FullName,System.IO.Path.GetFileNameWithoutExtension(f.Name),"Unknown artist",f.Directory?.Name??"",0,0,0,0,0,0,f.Length,0,f.LastWriteTimeUtc.Ticks,null);
        try {
            using var file = TagLib.File.Create(f.FullName);
            var t=file.Tag; var p=file.Properties;
            return basic with { Title=string.IsNullOrWhiteSpace(t.Title)?basic.Title:t.Title,
                Artist=t.JoinedPerformers is {Length:>0} a?a:basic.Artist, Album=t.Album??basic.Album,
                Disc=t.Disc,Number=t.Track,Bits=p.BitsPerSample, Hz=p.AudioSampleRate, Channels=p.AudioChannels,
                Rate=p.AudioBitrate,Seconds=p.Duration.TotalSeconds, Gain=double.IsFinite(t.ReplayGainTrackGain)?t.ReplayGainTrackGain:null };
        } catch { return basic; }
    }
    public (byte[]? art,string? lyrics) Extras() {
        byte[]? art=null; string? lyrics=null;
        try {
            using var file=TagLib.File.Create(Path);
            var tag=file.Tag;
            art=(tag.Pictures.FirstOrDefault(p=>p.Type==TagLib.PictureType.FrontCover)??tag.Pictures.FirstOrDefault())?.Data.Data;
            lyrics=tag.Lyrics;
            if(file.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment x)
                lyrics=x.GetFirstField("SYNCEDLYRICS")??x.GetFirstField("LYRICS")??lyrics;
        } catch {}
        if(art==null) foreach(var name in new[]{"cover.jpg","folder.jpg","cover.png","folder.png"}) {
            var candidate=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!,name);
            try { if(File.Exists(candidate)){art=File.ReadAllBytes(candidate); break;} } catch {}
        }
        return (art,lyrics);
    }
}
record Line(double At,string Text);
static class Lyrics {
    static readonly Regex stamp=new(@"\[(\d+):(\d{1,2})(?:[.:](\d{1,3}))?\]");
    public static List<Line> Parse(string text) {
        var timed=new List<Line>();
        var offset=Regex.Match(text,@"(?i)\[offset:([+-]?\d+)\]");
        int.TryParse(offset.Groups[1].Value,out int ms);
        foreach(var row in text.Split('\n')) {
            var clean=Regex.Replace(stamp.Replace(row,""),@"<\d+:\d+[.:]\d+>","").Trim();
            foreach(Match m in stamp.Matches(row)) {
                if(!int.TryParse(m.Groups[1].Value,out int min)) continue;
                var t=min*60.0+int.Parse(m.Groups[2].Value)+(int.Parse(m.Groups[3].Value.PadRight(3,'0'))-ms)/1000.0;
                timed.Add(new(t,clean.Length==0?"⋯":clean));
            }
        }
        return timed.Count>0?timed.OrderBy(l=>l.At).ToList():text.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(s=>new Line(double.MaxValue,s.Trim())).ToList();
    }
}
class Prefs {
    public string Folder {get;set;}="";
    public string Last {get;set;}="";
    public double Volume {get;set;}=75;
    public bool ShowLyrics {get;set;}=true;
    public bool Gain {get;set;}
    public bool Watch {get;set;}=true;
    public List<string> Favorites {get;set;}=new();
    public string[] Queue {get;set;}=[];
    public double Position {get;set;}
}
