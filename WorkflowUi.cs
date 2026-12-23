using System;
using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Axisnetextr
{
    public static class WorkflowProjectFiles
    {
        private sealed class Location { public Location() {} public string Path; public string RecoveryId=Guid.NewGuid().ToString("N"); }
        private static readonly ConditionalWeakTable<ArchitecturalProject,Location> Locations = new ConditionalWeakTable<ArchitecturalProject,Location>();
        public static string PathFor(ArchitecturalProject project) { return Locations.GetOrCreateValue(project).Path; }
        public static void Remember(ArchitecturalProject project,string path) { Locations.GetOrCreateValue(project).Path=path; }
        public static string RecoveryPath(ArchitecturalProject project)
        {
            var location=Locations.GetOrCreateValue(project);
            return string.IsNullOrWhiteSpace(location.Path)?System.IO.Path.Combine(System.IO.Path.GetTempPath(),"EasyBIM-Recovery",location.RecoveryId+".autosave.json"):location.Path+".autosave.json";
        }
        public static void SaveRecovery(ArchitecturalProject project)
        {
            var original=PathFor(project);var recovery=RecoveryPath(project);Directory.CreateDirectory(System.IO.Path.GetDirectoryName(recovery));
            try{Save(project,recovery);}finally{Remember(project,original);}
        }
        public static void Save(ArchitecturalProject project,string path)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,JsonConvert.SerializeObject(project,Formatting.Indented),new System.Text.UTF8Encoding(false));
                if(File.Exists(path))File.Replace(temp,path,path+".previous.json");else File.Move(temp,path);
                Remember(project,path);
            }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }
    }
    // Shared with slicing, economics and reinforcement. Window scoped: never restyle the host.
    public static partial class WorkflowUi
    {
        public static string BuildLabel {get{return "版本 "+typeof(WorkflowUi).Assembly.ManifestModule.ModuleVersionId.ToString().Substring(0,8);}}
        private static readonly ConditionalWeakTable<Panel,System.Collections.Generic.Dictionary<string,bool>> Expanded = new ConditionalWeakTable<Panel,System.Collections.Generic.Dictionary<string,bool>>();
        public static void Apply(Window window)
        {
            if (!window.Resources.MergedDictionaries.Any(d => d.Source != null && d.Source.ToString().Contains("EconomicsTheme.xaml")))
                window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Axisnetextr;component/EconomicsTheme.xaml", UriKind.Relative) });
            window.FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei");
            window.FontSize = 14;
            window.Background = Brushes.White;
            window.Foreground = new SolidColorBrush(Color.FromRgb(15,23,42));
            window.UseLayoutRounding = true;
            window.SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            window.SourceInitialized += (s,e) => FitToDesktop(window);
        }
        public static void Primary(Button button)
        {
            button.SetResourceReference(FrameworkElement.StyleProperty, "EconomicsPrimary");
        }
        public static WrapPanel CommandBand(Panel parent,string caption)
        {
            var row=new WrapPanel{Margin=new Thickness(0,2,10,2),VerticalAlignment=VerticalAlignment.Center};
            row.Children.Add(new TextBlock{Text=caption,FontWeight=FontWeights.SemiBold,Foreground=new SolidColorBrush(Color.FromRgb(71,85,105)),Margin=new Thickness(6,0,8,0),VerticalAlignment=VerticalAlignment.Center});
            parent.Children.Add(new Border{Child=row,Background=new SolidColorBrush(Color.FromRgb(248,250,252)),BorderBrush=new SolidColorBrush(Color.FromRgb(226,232,240)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(3),Margin=new Thickness(0,2,8,2)});
            return row;
        }
        public static void SectionHeading(Panel parent,string caption)
        {
            parent.Children.Add(new TextBlock{Text=caption,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=new SolidColorBrush(Color.FromRgb(16,88,121)),Margin=new Thickness(0,16,0,6),TextWrapping=TextWrapping.Wrap});
        }
        public static StackPanel Group(Panel parent, string title)
        {return Group(parent,title,false);}
        public static StackPanel Group(Panel parent, string title,bool initiallyExpanded)
        {
            var content = new StackPanel { Margin = new Thickness(8,4,0,8) };
            var states=Expanded.GetOrCreateValue(parent);bool open;
            var expander=new Expander { Header = title, Content = content, IsExpanded=states.TryGetValue(title,out open)?open:initiallyExpanded };
            expander.Expanded+=(s,e)=>{if(e.OriginalSource==expander)states[title]=true;};
            expander.Collapsed+=(s,e)=>{if(e.OriginalSource==expander)states[title]=false;};
            parent.Children.Add(expander);
            return content;
        }
    }
}
