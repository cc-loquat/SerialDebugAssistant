using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Collections.Concurrent;
using System.Windows.Threading;

namespace SerialDebugAssistant.Views.Controls;

public partial class DataDisplayPanel : UserControl
{
    private readonly ConcurrentQueue<(string Text, string Direction, string Timestamp)> _pendingLines = new();
    private readonly DispatcherTimer _displayTimer;
    private const int MaxDisplayedLines = 3000;
    public DataDisplayPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        _displayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _displayTimer.Tick += (_, _) => FlushPendingLines();
        _displayTimer.Start();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ViewModels.MainViewModel oldVm)
        {
            oldVm.DataLineReceived -= AppendColoredLine;
            oldVm.ClearReceivedRequested -= ClearRecvBox;
        }
        if (e.NewValue is ViewModels.MainViewModel vm)
        {
            vm.DataLineReceived += AppendColoredLine;
            vm.ClearReceivedRequested += ClearRecvBox;
        }
    }

    private void AppendColoredLine(string text, string direction, string timestamp)
    {
        _pendingLines.Enqueue((text, direction, timestamp));
    }

    private void FlushPendingLines()
    {
        var count = 0;
        while (count++ < 500 && _pendingLines.TryDequeue(out var item))
        {
            var brush = item.Direction == "TX"
                ? (Brush)Application.Current.Resources["TxTextBrush"]
                : (Brush)Application.Current.Resources["RxTextBrush"];

            var para = new Paragraph
            {
                Margin = new Thickness(0),
                LineHeight = 1
            };

            para.Inlines.Add(new Run($"[{item.Timestamp}] [{item.Direction}] {item.Text}") { Foreground = brush });

            RecvBox.Document.Blocks.Add(para);
        }
        while (RecvBox.Document.Blocks.Count > MaxDisplayedLines)
            RecvBox.Document.Blocks.Remove(RecvBox.Document.Blocks.FirstBlock);
        RecvBox.ScrollToEnd();
    }

    private void ClearRecvBox()
    {
        while (_pendingLines.TryDequeue(out _)) { }
        Dispatcher.Invoke(() => RecvBox.Document.Blocks.Clear());
    }

    private void SendBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            int caret = SendBox.CaretIndex;
            SendBox.Text = SendBox.Text.Insert(caret, "\n");
            SendBox.CaretIndex = caret + 1;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (DataContext is ViewModels.MainViewModel vm && vm.SendCommand.CanExecute(null))
                vm.SendCommand.Execute(null);
        }
    }
}
