using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Axisnetextr
{
    public partial class StructuralAnalysisProgressWindow : Window
    {
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private readonly DispatcherTimer timer;
        private int currentPercent;
        private bool allowClose;

        public StructuralAnalysisProgressWindow()
        {
            InitializeComponent();
            WorkflowUi.Apply(this);
            // 330px 在 Windows 125%/150% 缩放时会压缩中部内容，导致运行状态栏被裁切。
            // 在代码中设置尺寸，确保旧版 WPF 资源构建方式也能立即生效。
            Width = 560;
            Height = 410;
            MinWidth = 540;
            MinHeight = 380;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) => txtElapsed.Text = "已用时 " + elapsed.Elapsed.ToString(@"mm\:ss");
            timer.Start();
        }

        public void SetProgress(int percent, string stage, string detail)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            if (percent < currentPercent) percent = currentPercent;
            currentPercent = percent;
            progressAnalysis.Value = percent;
            txtPercent.Text = percent + "%";
            txtStage.Text = string.IsNullOrWhiteSpace(stage) ? "结构计算" : stage;
            txtDetail.Text = string.IsNullOrWhiteSpace(detail) ? "正在处理……" : detail;
            txtState.Text = percent >= 100 ? "已完成" : "进行中";
        }

        protected override void OnClosed(EventArgs e)
        {
            timer.Stop();
            base.OnClosed(e);
        }

        public void CloseFromHost()
        {
            allowClose = true;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!allowClose) e.Cancel = true;
            base.OnClosing(e);
        }
    }

    public sealed class StructuralAnalysisProgressHost : IDisposable
    {
        private readonly ManualResetEventSlim ready = new ManualResetEventSlim(false);
        private Thread thread;
        private StructuralAnalysisProgressWindow window;
        private Exception startupError;
        private bool closed;

        public StructuralAnalysisProgressHost()
        {
            thread = new Thread(RunWindow) { IsBackground = true, Name = "EasyBIM Structural Progress" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            if (startupError != null) throw new InvalidOperationException("无法创建结构计算进度窗口。", startupError);
        }

        private void RunWindow()
        {
            try
            {
                window = new StructuralAnalysisProgressWindow();
                window.Closed += (s, e) => Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                window.Show();
            }
            catch (Exception ex) { startupError = ex; }
            finally { ready.Set(); }
            if (startupError == null) Dispatcher.Run();
        }

        public void Report(int percent, string stage, string detail)
        {
            var target = window;
            if (closed || target == null) return;
            target.Dispatcher.BeginInvoke(new Action(() => target.SetProgress(percent, stage, detail)), DispatcherPriority.Background);
        }

        public void Close()
        {
            if (closed) return;
            closed = true;
            var target = window;
            if (target != null && !target.Dispatcher.HasShutdownStarted)
                target.Dispatcher.BeginInvoke(new Action(target.CloseFromHost), DispatcherPriority.Background);
            if (thread != null && thread.IsAlive) thread.Join(2000);
        }

        public void Dispose()
        {
            Close();
            ready.Dispose();
        }
    }
}
