using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using VirtualKey = Windows.System.VirtualKey;
using Microsoft.UI.Text;

namespace Gapless;
public sealed partial class MainWindow : Window {
    static readonly string? test=Environment.GetEnvironmentVariable("GAPLESS_CHECK");
    static readonly string home=test??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GaplessNative");
    static readonly string[] formats=[".mp3",".flac",".wav",".m4a",".aac",".wma",".ogg",".opus",".alac",".aif",".aiff",".mka",".mp4"];
    readonly MediaPlayer engine=new(){AutoPlay=false};
    readonly System.Collections.Concurrent.ConcurrentQueue<string> trace=new();
    void TraceTest(string text){if(test!=null)trace.Enqueue(text);}
    MediaPlaybackList queue=new();
    List<Track> library=new(), visible=new(), order=new();
    Prefs cfg=new();
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromMilliseconds(175)};
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromSeconds(2)};
    FileSystemWatcher? watcher;
    Track? current;
    List<Line> lines=new();
    int focus=-1, scan, revision;
    bool testing;
    bool ready, moving, closed;
    double restore;
    nint Handle=>WinRT.Interop.WindowNative.GetWindowHandle(this);
    public MainWindow() {
        BuildView();
        Directory.CreateDirectory(home);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1080,800));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"Gapless.ico"));
        try { cfg=Read<Prefs>("settings.json")??new(); } catch {}
        Volume.Value=cfg.Volume;
        Gain.IsChecked=cfg.Gain;
        Monitor.IsChecked=cfg.Watch;
        LyricsToggle.IsChecked=cfg.ShowLyrics;
        LibraryToggle.IsChecked=false;
        ready=true;
        ApplyVolume();
        engine.MediaEnded+=(_,_)=>TraceTest("end");
        engine.PlaybackSession.PlaybackStateChanged+=(s,_)=>TraceTest(s.PlaybackState.ToString());
        engine.MediaFailed+=(_,e)=>TraceTest(e.Error+" "+e.ErrorMessage);
        engine.MediaFailed+=(_,e)=>DispatcherQueue.TryEnqueue(()=>Message("Playback failed. "+e.ErrorMessage));
        engine.MediaOpened+=(_,_)=>DispatcherQueue.TryEnqueue(()=>{
            if(restore>0){SeekTo(restore);restore=0;}
        });
        clock.Tick+=(_,_)=>Tick();
        debounce.Tick+=(_,_)=>{debounce.Stop();_=Scan(cfg.Folder,false);};
        Root.KeyDown+=(_,e)=>{
            if(e.OriginalSource is TextBox) return;
            if(e.Key==VirtualKey.Space && e.OriginalSource is not ButtonBase){if(current!=null){if(engine.PlaybackSession.PlaybackState==MediaPlaybackState.Playing)engine.Pause();else engine.Play();}e.Handled=true;}
        };
        Root.Loaded+=async (_,_)=>{
            Layout(); clock.Start();
            try {
                var args=Environment.GetCommandLineArgs().Skip(1).Where(s=>File.Exists(s)||Directory.Exists(s)).ToArray();
                if(test!=null) await Scan(test,true);
                else if(args.Length>0) await Import(args);
                else if(Directory.Exists(cfg.Folder)) await Scan(cfg.Folder,false);
                else if(cfg.Queue.Length>0) await Import(cfg.Queue,false);
                else EmptyLyrics();
            } catch(Exception ex){Fail(ex);}
        };
        Closed+=(_,_)=>{
            closed=true;scan++;revision++;clock.Stop();debounce.Stop();watcher?.Dispose();
            cfg.Position=engine.PlaybackSession.Position.TotalSeconds;
            cfg.Queue=order.Select(t=>t.Path).ToArray();
            cfg.Last=current?.Path??"";cfg.ShowLyrics=LyricsToggle.IsChecked==true;
            Save("settings.json",cfg);engine.Dispose();
        };
    }
    T? Read<T>(string name)=>JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(home,name)));
    void Save<T>(string name,T value){
        try{var file=Path.Combine(home,name);File.WriteAllText(file+".tmp",JsonSerializer.Serialize(value));File.Move(file+".tmp",file,true);}
        catch(Exception ex){Message(ex.Message);}
    }
    void Message(string s){Status.Text=s;ToolTipService.SetToolTip(Status,s);}
    void Fail(Exception ex){Message(ex.Message);if(test!=null)File.WriteAllText(Path.Combine(Path.GetTempPath(),"Gapless-error.txt"),ex.ToString());}
    void RootResize(object sender,SizeChangedEventArgs e){if(ready) Layout();}
    void Layout(){
        bool shelf=LibraryToggle.IsChecked==true, words=LyricsToggle.IsChecked==true;
        double w=Root.ActualWidth,h=Root.ActualHeight;
        if(shelf && w<1000)words=false;
        if(w<710 && current==null)words=false;
        bool player=w>=710||(!shelf&&!words);
        Shelf.Visibility=shelf?Visibility.Visible:Visibility.Collapsed;
        Words.Visibility=words?Visibility.Visible:Visibility.Collapsed;
        Player.Visibility=player?Visibility.Visible:Visibility.Collapsed;
        ShelfCol.Width=shelf?(player?new GridLength(Math.Min(w*.32,350)):new GridLength(1,GridUnitType.Star)):new GridLength(0);
        PlayerCol.Width=player?new GridLength(1,GridUnitType.Star):new GridLength(0);
        WordsCol.Width=words?new GridLength(.9,GridUnitType.Star):new GridLength(0);
        var width=(w-(shelf?ShelfCol.Width.Value:0))/(words?1.9:1);
        CoverFrame.Width=CoverFrame.Height=Math.Clamp(Math.Min(width*.65,h-(current==null?445:410)),48,390);
    }
    void ToggleLibrary(object s,RoutedEventArgs e){ Layout(); }
    void ToggleLyrics(object s,RoutedEventArgs e){if(LyricsToggle.IsChecked==true && Root.ActualWidth<1000)LibraryToggle.IsChecked=false;Layout();focus=-1;}
    async void ChooseFolder(object s,RoutedEventArgs e){
        try{
            var picker=new FolderPicker();picker.FileTypeFilter.Add("*");WinRT.Interop.InitializeWithWindow.Initialize(picker,Handle);
            var dir=await picker.PickSingleFolderAsync();if(dir!=null)await Scan(dir.Path,true);
        }catch(Exception ex){Fail(ex);}
    }
    FileOpenPicker Picker(IEnumerable<string> extensions){
        var p=new FileOpenPicker();WinRT.Interop.InitializeWithWindow.Initialize(p,Handle);
        foreach(var ext in extensions)p.FileTypeFilter.Add(ext);return p;
    }
    async void OpenFiles(object s,RoutedEventArgs e){
        try{var files=await Picker(formats.Concat([".m3u",".m3u8"])).PickMultipleFilesAsync();
        if(files.Count>0)await Import(files.Select(f=>f.Path).ToArray());}catch(Exception ex){Fail(ex);}
    }
    void DragOverFiles(object sender,DragEventArgs e){if(e.DataView.Contains(StandardDataFormats.StorageItems))e.AcceptedOperation=DataPackageOperation.Copy;}
    async void DropFiles(object sender,DragEventArgs e){
        try{if(e.DataView.Contains(StandardDataFormats.StorageItems))await Import((await e.DataView.GetStorageItemsAsync()).Select(i=>i.Path).ToArray());}catch(Exception ex){Fail(ex);}
    }
    static IEnumerable<string> Files(string root)=>Directory.EnumerateFiles(root,"*",new EnumerationOptions{
        RecurseSubdirectories=true, IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden
    }).Where(f=>formats.Contains(Path.GetExtension(f),StringComparer.OrdinalIgnoreCase));
    async Task Import(string[] paths,bool play=true){
        if(paths.Length==1 && Directory.Exists(paths[0])){await Scan(paths[0],true);return;}
        int id=++scan;
        var songs=await Task.Run(()=>{
            var files=new List<string>();
            foreach(var path in paths){
                if(Directory.Exists(path))files.AddRange(Files(path));
                else if(Path.GetExtension(path).ToLowerInvariant() is ".m3u" or ".m3u8"){
                    foreach(var line in File.ReadLines(path).Select(x=>x.Trim()).Where(x=>x.Length>0&&!x.StartsWith('#'))){
                        if(Uri.TryCreate(line,UriKind.Absolute,out var uri)&&!uri.IsFile)continue;
                        var local=uri?.LocalPath??Path.GetFullPath(line,Path.GetDirectoryName(path)!);
                        if(!local.StartsWith(@"\\") && File.Exists(local))files.Add(local);
                    }
                } else if(File.Exists(path))files.Add(path);
            }
            return files.Select(f=>Track.Read(new FileInfo(f))).ToList();
        });
        if(id!=scan)return;
        if(songs.Count==0){Message("No local tracks found.");return;}
        library=library.Concat(songs).DistinctBy(x=>x.Path).ToList();ShowList();Build(songs,0,play);
    }
    async Task Scan(string root,bool replace){
        if(!Directory.Exists(root)){Message("Choose an available music folder.");return;}
        int id=++scan;Message("Reading music folder…");
        try{
            var result=await Task.Run(()=>{
                Dictionary<string,Track> cache=new();
                try{cache=Read<List<Track>>("tracks.json")?.ToDictionary(t=>t.Path)??new();}catch{}
                var songs=new List<Track>();
                foreach(var name in Files(root)){
                    if(id!=scan)break;
                    try{
                        var f=new FileInfo(name);
                        songs.Add(cache.TryGetValue(name,out var t)&&t.Size==f.Length&&t.Modified==f.LastWriteTimeUtc.Ticks?t:Track.Read(f));
                    }catch(IOException){}catch(UnauthorizedAccessException){}
                }
                return songs.OrderBy(t=>t.Artist).ThenBy(t=>t.Album).ThenBy(t=>t.Disc).ThenBy(t=>t.Number).ThenBy(t=>t.Path).ToList();
            });
            if(id!=scan)return;
            if(result.Count==0){Message("No supported audio files found in this folder.");return;}
            cfg.Folder=root;library=result;Watch();ShowList();Message("");
            if(replace||current==null){
                var tracks=result;
                if(!replace && cfg.Queue.Length>0){
                    var map=result.ToDictionary(t=>t.Path);
                    var saved=cfg.Queue.Where(map.ContainsKey).Select(p=>map[p]).ToList();
                    if(saved.Count>0)tracks=saved;
                }
                var idx=replace?0:tracks.FindIndex(t=>t.Path==cfg.Last);
                restore=idx>=0&&!replace?cfg.Position:0;Build(tracks,Math.Max(0,idx),false);
            }
            await Task.Run(()=>SaveCache(result,id));
        }catch(Exception ex){Fail(ex);}
    }
    void SaveCache(List<Track> tracks,int id){
        try{var path=Path.Combine(home,"tracks.json");var tmp=path+"."+id;File.WriteAllText(tmp,JsonSerializer.Serialize(tracks));if(id==scan)File.Move(tmp,path,true);else File.Delete(tmp);}catch{}
    }
    void Watch(){
        watcher?.Dispose();watcher=null;
        if(!cfg.Watch||!Directory.Exists(cfg.Folder)||test!=null)return;
        try{
            watcher=new(cfg.Folder){IncludeSubdirectories=true};
            FileSystemEventHandler f=(_,_)=>DispatcherQueue.TryEnqueue(()=>{if(!closed){debounce.Stop();debounce.Start();}});
            watcher.Created+=f;watcher.Deleted+=f;watcher.Changed+=f;watcher.Renamed+=(s,e)=>f(s,e);
            watcher.EnableRaisingEvents=true;
        }catch(Exception ex){Message(ex.Message);}
    }
    void ChangeMonitor(object s,RoutedEventArgs e){cfg.Watch=Monitor.IsChecked;Watch();}
    async void Refresh(object s,RoutedEventArgs e)=>await Scan(cfg.Folder,false);
    void Filter(object sender,TextChangedEventArgs e){if(ready)ShowList();}
    void Sort(object sender,SelectionChangedEventArgs e){if(ready)ShowList();}
    void ShowList(){
        IEnumerable<Track> src=Mode.SelectedIndex switch {1=>library.OrderBy(t=>t.Album).ThenBy(t=>t.Disc).ThenBy(t=>t.Number),2=>library.OrderBy(t=>t.Artist),3=>library.Where(t=>cfg.Favorites.Contains(t.Path)),4=>order,_=>library.OrderBy(t=>t.Title)};
        var q=Search.Text.Trim();visible=src.Where(t=>q==""||(t.Title+" "+t.Caption).Contains(q,StringComparison.CurrentCultureIgnoreCase)).ToList();
        Tracks.ItemsSource=visible; Count.Text=library.Count+" tracks";
    }
    void Favorite(object sender,RoutedEventArgs e){
        if(current==null)return;cfg.Favorites.Remove(current.Path);if(Fav.IsChecked==true)cfg.Favorites.Add(current.Path);ShowList();
    }
    void ChooseSong(object sender,ItemClickEventArgs e){Build(visible,visible.IndexOf((Track)e.ClickedItem),true);if(Root.ActualWidth<710){LibraryToggle.IsChecked=LyricsToggle.IsChecked=false;Layout();}}
    void PlayAll(object sender,RoutedEventArgs e)=>Build(visible,0,true);
    async void ReportPlaybackError(string reason){
        try{
            var devices=await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
            if(!closed)Message(devices.Count==0?"No audio output detected. Connect speakers or headphones, then select the track again.":"Unable to play track. "+reason);
        }catch{if(!closed)Message(reason);}
    }
    async void BindLocalFile(MediaBinder sender,MediaBindingEventArgs args){
        var token=args.GetDeferral();
        try {
            var file=await Windows.Storage.StorageFile.GetFileFromPathAsync(sender.Token);
            args.SetStorageFile(file);
            TraceTest("Storage file bound");
        } catch(Exception ex){
            DispatcherQueue.TryEnqueue(()=>Message("Could not open local audio. "+ex.Message));
        } finally {token.Complete();}
    }
    void Build(List<Track> songs,int index,bool play){
        if(songs.Count==0||index<0)return;
        try{
            var list=new MediaPlaybackList();
            list.ItemFailed+=(_,e)=>DispatcherQueue.TryEnqueue(()=>{
                string reason=e.Error.ErrorCode+" "+e.Error.ExtendedError?.Message;
                TraceTest(reason);
                if(queue==list)ReportPlaybackError(reason);
            });
            foreach(var song in songs){
                // Resolve local files as Windows storage items on demand.
                var binder=new MediaBinder { Token=song.Path };
                binder.Binding+=BindLocalFile;
                var source=MediaSource.CreateFromMediaBinder(binder);
                source.CustomProperties["path"]=song.Path;
                var item=new MediaPlaybackItem(source);
                var props=item.GetDisplayProperties();props.Type=Windows.Media.MediaPlaybackType.Music;
                props.MusicProperties.Title=song.Title;props.MusicProperties.Artist=song.Artist;
                props.MusicProperties.AlbumTitle=song.Album;item.ApplyDisplayProperties(props);
                list.Items.Add(item);
            }
            list.StartingItem=list.Items[index];
            list.AutoRepeatEnabled=Repeat.IsChecked==true;
            list.ShuffleEnabled=Shuffle.IsChecked==true;
            list.CurrentItemChanged+=(sender,args)=>DispatcherQueue.TryEnqueue(()=>{
                TraceTest($"Track {sender.CurrentItemIndex} ({args.Reason})");
                if(closed||queue!=sender||sender.CurrentItem==null)return;
                var pos=sender.Items.IndexOf(sender.CurrentItem);
                if(pos>=0 && pos<order.Count && current!=order[pos])Display(order[pos]);
            });
            engine.Pause();order=songs.ToList();queue=list;engine.Source=list;
            Display(order[index]);if(play){restore=0;engine.Play();}
            if(Mode.SelectedIndex==4)ShowList();
        }catch(Exception ex){Fail(ex);}
    }
    async void Display(Track t){
        var v=++revision;current=t;Start.Visibility=Visibility.Collapsed;Layout();
        Fav.IsChecked=cfg.Favorites.Contains(t.Path);
        Song.Text=t.Title;Artist.Text=t.Artist;Album.Text=t.Album;Tech.Text=t.Technical;Stats.Text=t.Details;
        Title=t.Title+" • "+t.Artist+"  |  Gapless";ToolTipService.SetToolTip(Tech,Info(t));
        ApplyVolume();Cover.Source=Backdrop.Source=null;MusicNote.Visibility=Visibility.Visible;
        lines.Clear();Lines.Children.Clear();SourceText.Text="Lyrics";focus=-1;
        try{
            var extra=await Task.Run(t.Extras);if(v!=revision)return;
            string? text=extra.lyrics;string from="Embedded";
            var side=Path.ChangeExtension(t.Path,".lrc");
            if(File.Exists(side)){text=await File.ReadAllTextAsync(side);from="LRC";}
            if(v!=revision)return;
            if(string.IsNullOrWhiteSpace(text))EmptyLyrics();else Render(text,from);
            if(extra.art is {Length:>0} bytes){
                using var stream=new InMemoryRandomAccessStream();
                await stream.WriteAsync(bytes.AsBuffer());stream.Seek(0);
                var cover=new BitmapImage{DecodePixelWidth=880};await cover.SetSourceAsync(stream);
                if(v!=revision)return;
                Cover.Source=cover;MusicNote.Visibility=Visibility.Collapsed;
                stream.Seek(0);
                var decoder=await BitmapDecoder.CreateAsync(stream);
                var pixels=await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,
                    new BitmapTransform{ScaledWidth=8,ScaledHeight=8,InterpolationMode=BitmapInterpolationMode.Fant},
                    ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage);
                var thumb=new WriteableBitmap(8,8);
                using(var dest=thumb.PixelBuffer.AsStream())dest.Write(pixels.DetachPixelData());
                thumb.Invalidate();if(v==revision)Backdrop.Source=thumb;
            }
            if(test!=null && t.Title=="01" && !testing){
                testing=true;
                try { await CheckLayout(); } catch(Exception ex) { Debug.WriteLine(ex); }
                if(Cover.Source==null||order.Count!=2||queue.Items.Count!=2||lines.Count!=2||lines[1].At!=.5||!lines[0].Text.Contains("हिंदी")||t.Hz!=44100)throw new Exception($"Check failed {order.Count} {lines.Count} {t.Hz}");
                var outputs=await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
                TraceTest($"Audio endpoints: {outputs.Count}");
                engine.Play();
                double maxPosition=0;
                for(int attempt=0;attempt<80;attempt++){
                    await Task.Delay(100);
                    maxPosition=Math.Max(maxPosition,engine.PlaybackSession.Position.TotalSeconds);
                    if(queue.CurrentItemIndex==1 && maxPosition>0)break;
                }
                if(outputs.Count>0 && (maxPosition==0 || queue.CurrentItemIndex!=1))
                    throw new Exception("Playback failed: "+string.Join(" / ",trace));
                await VerifyDecode();
                var report=$"Two WAV items queued, 44.1 kHz metadata, Hindi LRC and 500 ms timestamp verified. Playback: {engine.PlaybackSession.PlaybackState}, position={maxPosition}, item={queue.CurrentItemIndex}, status={Status.Text} {string.Join(" / ",trace)}";
                engine.Pause();
                File.WriteAllText(Path.Combine(test,"passed.txt"),report);
            }
        }catch(Exception ex){if(v==revision)Fail(ex);}
    }
    async Task VerifyDecode(){
        // On headless Windows machines verify PCM through Media Foundation
        // independently of the real-time output device.
        foreach(var track in order){
            var file=await Windows.Storage.StorageFile.GetFileFromPathAsync(track.Path);
            using var input=await file.OpenReadAsync();
            using var output=new InMemoryRandomAccessStream();
            var profile=Windows.Media.MediaProperties.MediaEncodingProfile.CreateWav(
                Windows.Media.MediaProperties.AudioEncodingQuality.High);
            profile.Audio.SampleRate=48000;
            profile.Audio.ChannelCount=2;
            profile.Audio.BitsPerSample=16;
            var converter=new Windows.Media.Transcoding.MediaTranscoder { AlwaysReencode=true };
            var result=await converter.PrepareStreamTranscodeAsync(input,output,profile);
            if(!result.CanTranscode) throw new Exception("Decode: "+result.FailureReason);
            await result.TranscodeAsync();
            output.Seek(0);
            using var pcm=new MemoryStream();
            await output.AsStreamForRead().CopyToAsync(pcm);
            var bytes=pcm.ToArray();
            int data=bytes.AsSpan().IndexOf("data"u8)+8;
            if(data<8 || bytes.Length-data<190000 || !bytes.Skip(data).Any(x=>x!=0))
                throw new Exception("No decoded audio in "+track.Title);
            TraceTest($"Windows decoded {track.Title}: {bytes.Length-data} PCM bytes");
        }
    }
    async Task CheckLayout(){
        await Task.Delay(750);
        Root.UpdateLayout();
        var bitmap=new RenderTargetBitmap();
        await bitmap.RenderAsync(Root);
        var pixels=await bitmap.GetPixelsAsync();
        using var memory=new InMemoryRandomAccessStream();
        var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,memory);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bitmap.PixelWidth,(uint)bitmap.PixelHeight,96,96,pixels.ToArray());
        await encoder.FlushAsync();
        memory.Seek(0);
        using var file=File.Create(Path.Combine(test!,"window.png"));
        await memory.AsStreamForRead().CopyToAsync(file);
    }
    void PlayPause(object s,RoutedEventArgs e){
        if(current==null){ChooseFolder(s,e);return;}
        if(engine.PlaybackSession.PlaybackState==MediaPlaybackState.Playing)engine.Pause();else engine.Play();
    }
    void Next(object s,RoutedEventArgs e){if(order.Count==0)return;try{if(queue.MoveNext()==null)queue.MoveTo(0);engine.Play();}catch{SeekTo(0);}}
    void Previous(object s,RoutedEventArgs e){if(order.Count==0)return;if(engine.PlaybackSession.Position.TotalSeconds>3){SeekTo(0);return;}try{if(queue.MovePrevious()==null)queue.MoveTo((uint)order.Count-1);engine.Play();}catch{SeekTo(0);}}
    void Loop(object s,RoutedEventArgs e)=>queue.AutoRepeatEnabled=Repeat.IsChecked==true;
    void Mix(object s,RoutedEventArgs e)=>queue.ShuffleEnabled=Shuffle.IsChecked==true;
    void ChangeGain(object s,RoutedEventArgs e){cfg.Gain=Gain.IsChecked;ApplyVolume();}
    void SetVolume(object sender,RangeBaseValueChangedEventArgs e){if(ready){cfg.Volume=e.NewValue;ApplyVolume();}}
    void ApplyVolume()=>engine.Volume=Math.Clamp(cfg.Volume/100*Math.Pow(10,(cfg.Gain?current?.Gain??0:0)/20),0,1);
    void Scrub(object sender,RangeBaseValueChangedEventArgs e){if(ready&&!moving)SeekTo(e.NewValue);}
    void SeekTo(double sec){if(engine.PlaybackSession.CanSeek)engine.PlaybackSession.Position=TimeSpan.FromSeconds(Math.Max(0,sec));}
    static string Time(double sec)=>TimeSpan.FromSeconds(Math.Max(0,sec)).ToString(sec>=3600?@"h\:mm\:ss":@"m\:ss");
    void Tick(){
        if(current==null||closed)return;
        var session=engine.PlaybackSession;var sec=session.Position.TotalSeconds;
        PlayIcon.Glyph=session.PlaybackState==MediaPlaybackState.Playing?"\uE769":"\uE768";
        var duration=session.NaturalDuration.TotalSeconds;if(duration<=0)duration=current.Seconds;
        moving=true; Seek.Maximum=Math.Max(1,duration);Seek.Value=Math.Min(sec,Seek.Maximum);moving=false;
        Elapsed.Text=Time(sec);Total.Text=Time(duration);
        var n=lines.FindLastIndex(l=>l.At<=sec);
        if(n==focus||Words.Visibility!=Visibility.Visible)return;
        focus=n;
        for(int i=0;i<Lines.Children.Count;i++)Lines.Children[i].Opacity=i==n?1:i<n?.31:.53;
        if(n>=0 && n<Lines.Children.Count){
            var child=(FrameworkElement)Lines.Children[n];
            var offset=child.TransformToVisual(Lines).TransformPoint(new Windows.Foundation.Point()).Y;
            Scroll.ChangeView(null,Math.Max(0,offset-Scroll.ActualHeight*.32),null,false);
        }
    }
    static FontFamily HindiFont()=>new FontFamily("ms-appx:///Fonts/NotoSansDevanagari-Regular.ttf#Noto Sans Devanagari, Nirmala UI, Mangal, Segoe UI");
    void EmptyLyrics(){
        Lines.Children.Clear();lines.Clear();focus=-1;SourceText.Text="Lyrics";
        Lines.Children.Add(new TextBlock{Foreground=new SolidColorBrush(Microsoft.UI.Colors.White),Text="Open a .lrc file or put it next to the song with the same name.",TextWrapping=TextWrapping.Wrap,Opacity=.64,FontSize=17});
    }
    void Render(string text,string from){
        lines=Lyrics.Parse(text);Lines.Children.Clear();focus=-1;
        bool synced=lines.Count>0&&lines[0].At!=double.MaxValue;
        SourceText.Text=(synced?"Synced":"Plain")+" · "+from;
        foreach(var l in lines){
            var block=new TextBlock{Foreground=new SolidColorBrush(Microsoft.UI.Colors.White),Text=l.Text,TextWrapping=TextWrapping.Wrap,FontSize=synced?23:18,FontWeight=synced?FontWeights.Bold:FontWeights.Normal,Opacity=synced?.53:.9};
            if(l.Text.Any(c=>c>='\u0900'&&c<='\u097f'))block.FontFamily=HindiFont();
            if(synced){block.Tapped+=(_,_)=>SeekTo(l.At);ToolTipService.SetToolTip(block,Time(l.At));}
            Lines.Children.Add(block);
        }
        Scroll.ChangeView(null,0,null,true);
    }
    async void LoadLrc(object s,RoutedEventArgs e){
        try{int v=revision;var file=await Picker([".lrc",".txt"]).PickSingleFileAsync();if(file==null)return;
        var text=await File.ReadAllTextAsync(file.Path);if(v==revision)Render(text,"Local file");}catch(Exception ex){Fail(ex);}
    }
    async void SaveQueue(object s,RoutedEventArgs e){
        try{
            var p=new FileSavePicker{SuggestedFileName="Gapless"};p.FileTypeChoices.Add("Playlist",new List<string>{".m3u8"});
            WinRT.Interop.InitializeWithWindow.Initialize(p,Handle);var f=await p.PickSaveFileAsync();
            if(f!=null)await File.WriteAllLinesAsync(f.Path,order.Select(t=>t.Path));
        }catch(Exception ex){Fail(ex);}
    }
    void Reveal(object s,RoutedEventArgs e){if(current!=null)Process.Start("explorer.exe","/select,\""+current.Path+"\"");}
    static string Info(Track t)=>t.Technical+"\n"+t.Details+"\n"+t.Caption+"\n"+Time(t.Seconds)+"  •  Track "+t.Number+"  •  Disc "+t.Disc+"\n"+(t.Gain is double gain?$"ReplayGain {gain:F2} dB\n":"")+t.Path;
    async void Details(object s,RoutedEventArgs e){
        if(current!=null)await new ContentDialog{XamlRoot=Root.XamlRoot,Title=current.Title,Content=new TextBlock{Text=Info(current),TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true},CloseButtonText="Close"}.ShowAsync();
    }
    async void Output(object sender,RoutedEventArgs e){
        try{
            var devices=await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
            var options=new ComboBox{ItemsSource=new[]{"Windows default"}.Concat(devices.Select(d=>d.Name)).ToArray(),SelectedIndex=0,MinWidth=250};
            var dlg=new ContentDialog{XamlRoot=Root.XamlRoot,Title="Audio output",Content=options,PrimaryButtonText="Apply",CloseButtonText="Cancel"};
            if(await dlg.ShowAsync()==ContentDialogResult.Primary)engine.AudioDevice=options.SelectedIndex>0?devices[options.SelectedIndex-1]:null;
        }catch(Exception ex){Fail(ex);}
    }
}
