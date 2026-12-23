using EBAPI.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Axisnetextr
{
    // A workflow owns its editors. A modeless child disables only its parent's
    // content, never the EasyBIM dispatcher or the host's plan and 3D views.
    internal static class WorkflowWindows
    {
        private static readonly Dictionary<Window,Document> Sessions = new Dictionary<Window,Document>();
        private static readonly Dictionary<Window,Window> Children = new Dictionary<Window,Window>();
        internal static void Open<T>(Document doc,Func<T> create) where T:Window
        {
            var active=Sessions.Keys.FirstOrDefault(w=>ReferenceEquals(Sessions[w],doc));
            if(active!=null)
            {
                if(active is T || Children.ContainsKey(active) || active is PlugIn_SlicingPanel panel && panel.IsWorking){Restore(active);return;}
                active.Close();
                if(Sessions.ContainsKey(active)){Restore(active);return;}
            }
            var window=create();
            Sessions.Add(window,doc);
            window.Closed+=(s,e)=>Sessions.Remove(window);
            try {window.Show();}
            catch {Sessions.Remove(window);throw;}
        }
        internal static void Restore(Window window)
        {
            var root=Root(window);
            if(root.WindowState==WindowState.Minimized)root.WindowState=WindowState.Normal;
            var current=root;
            while(Children.TryGetValue(current,out var next))current=next;
            if(current.WindowState==WindowState.Minimized)current.WindowState=WindowState.Normal;
            current.Activate();
        }
        private static Window Root(Window window)
        {
            while(window.Owner!=null && Children.TryGetValue(window.Owner,out var child) && ReferenceEquals(window,child))
                window=window.Owner;
            return window;
        }
        internal static void ViewModel(Window window)
        {
            var root=Root(window);
            root.WindowState=WindowState.Minimized;
            if(root.Owner?.IsVisible==true && root.Owner.IsEnabled)root.Owner.Activate();
        }
        internal static Button ViewButton(Panel host,Window window)
        {
            var button=WorkflowUi.Command(host,"查看模型","cube",()=>ViewModel(window));
            button.ToolTip="收起插件，在 EasyBIM 中切换平面或三维。再点原命令返回。";
            return button;
        }
        private static readonly DependencyProperty AcceptedProperty=DependencyProperty.RegisterAttached(
            "Accepted",typeof(bool),typeof(WorkflowWindows),new PropertyMetadata(false));
        internal static void Accept(Window window)
        {
            if(!Children.ContainsValue(window)){window.DialogResult=true;return;}
            window.SetValue(AcceptedProperty,true);
            window.Close();
        }
        internal static void ShowEditor(Window parent,Window child,Action commit)
        {
            ShowChild(parent,child,()=>{if((bool)child.GetValue(AcceptedProperty))commit();});
        }
        internal static void ShowChild(Window parent,Window child,Action complete=null)
        {
            if(Children.ContainsKey(parent)){Restore(parent);return;}
            if(parent.IsVisible)child.Owner=parent;
            var content=parent.Content as UIElement;
            var enabled=content?.IsEnabled==true;
            Children[parent]=child;
            if(content!=null)content.IsEnabled=false;
            bool parentClosing=false;
            System.ComponentModel.CancelEventHandler closing=null;
            EventHandler closed=null;
            void ChildStateChanged(object sender,EventArgs args)
            {
                if(child.WindowState==WindowState.Minimized && Root(parent).WindowState!=WindowState.Minimized)
                    ViewModel(parent);
            }
            void Release()
            {
                parent.Closing-=closing;
                child.Closed-=closed;
                child.StateChanged-=ChildStateChanged;
                Children.Remove(parent);
                if(content!=null)content.IsEnabled=enabled;
            }
            closing=(s,e)=>{
                if(e.Cancel)return;
                parentClosing=true;
                child.Close();
                if(Children.ContainsKey(parent)){parentClosing=false;e.Cancel=true;}
            };
            closed=(s,e)=>{
                Release();
                if(parentClosing || !parent.IsVisible)return;
                try {complete?.Invoke();}
                catch(Exception ex){MessageBox.Show(parent,ex.GetBaseException().Message,parent.Title);}
            };
            parent.Closing+=closing;
            child.Closed+=closed;
            child.StateChanged+=ChildStateChanged;
            try {child.Show();}
            catch {Release();throw;}
        }
    }
}
