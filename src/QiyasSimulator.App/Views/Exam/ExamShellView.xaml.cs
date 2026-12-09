using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QiyasSimulator.App.ViewModels;

namespace QiyasSimulator.App.Views.Exam;

public partial class ExamShellView : UserControl
{
    private ExamKioskViewModel? _boundVm;

    private bool _isDraggingFormulas;
    private Point _formulasDragStart;
    private Point _formulasStartOffset;

    private bool _isDraggingScratchpad;
    private Point _scratchpadDragStart;
    private Point _scratchpadStartOffset;

    public ExamShellView()
    {
        InitializeComponent();
    }

    private void OnExamDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundVm is not null)
            _boundVm.QuestionViewReloaded -= OnQuestionViewReloaded;

        _boundVm = DataContext as ExamKioskViewModel;

        if (_boundVm is not null)
        {
            _boundVm.QuestionViewReloaded += OnQuestionViewReloaded;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, EvaluateScrollGating);
        }
    }

    private void OnQuestionViewReloaded(object? sender, EventArgs e)
    {
        RightPaneScrollViewer.ScrollToTop();
        LeftPaneScrollViewer.ScrollToTop();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, EvaluateScrollGating);
    }

    private void OnWorkspaceScrollChanged(object sender, ScrollChangedEventArgs e) => EvaluateScrollGating();

    private void OnWorkspaceSizeChanged(object sender, SizeChangedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, EvaluateScrollGating);

    private void EvaluateScrollGating()
    {
        if (_boundVm is null || !_boundVm.IsActiveQuestionPhase)
            return;

        // Lock Next ONLY when either pane actually overflows (> 4px) until scrolled to bottom
        bool rightOverflows = RightPaneScrollViewer.ScrollableHeight > 4.0;
        bool leftOverflows = LeftPaneScrollViewer.ScrollableHeight > 4.0;
        bool hasOverflow = rightOverflows || leftOverflows;

        bool rightAtBottom = !rightOverflows ||
                             (RightPaneScrollViewer.VerticalOffset >= RightPaneScrollViewer.ScrollableHeight - 2.0);
        bool leftAtBottom = !leftOverflows ||
                            (LeftPaneScrollViewer.VerticalOffset >= LeftPaneScrollViewer.ScrollableHeight - 2.0);

        _boundVm.UpdateScrollGateStatus(hasOverflow, rightAtBottom && leftAtBottom);
    }

    private void OnChoiceRowClicked(object sender, MouseButtonEventArgs e)
    {
        if (_boundVm is not null && sender is FrameworkElement { DataContext: ChoiceItemViewModel choice })
            _boundVm.SelectChoiceCommand.Execute(choice.OptionId);
    }

    private void OnSurveyChoiceClicked(object sender, MouseButtonEventArgs e)
    {
        if (_boundVm is not null && sender is FrameworkElement { DataContext: SurveyChoiceViewModel choice })
            _boundVm.SelectSurveyRatingCommand.Execute(choice.Rating);
    }

    // --- Safe Clamped Parent-Space Dragging for Formulas Modal (المعادلات) ---

    private void OnFormulasOverlayVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            // Always reopen centered so the modal can never get lost off-screen
            FormulasTransform.X = 0;
            FormulasTransform.Y = 0;
        }
        else
        {
            _isDraggingFormulas = false;
        }
    }

    private void OnFormulasDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement handle)
        {
            _isDraggingFormulas = true;
            _formulasDragStart = e.GetPosition(ExamRootGrid);
            _formulasStartOffset = new Point(FormulasTransform.X, FormulasTransform.Y);
            handle.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnFormulasDragMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingFormulas) return;
        ApplyClampedDrag(FormulasFloatingPanel, FormulasTransform, _formulasDragStart, _formulasStartOffset, e.GetPosition(ExamRootGrid));
    }

    private void OnFormulasDragMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingFormulas && sender is UIElement handle)
        {
            _isDraggingFormulas = false;
            handle.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void OnFormulasDragLostCapture(object sender, MouseEventArgs e) => _isDraggingFormulas = false;

    // --- Safe Clamped Parent-Space Dragging for LCD Scratchpad (المسودة) ---

    private void OnScratchpadOverlayVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            ScratchpadTransform.X = 0;
            ScratchpadTransform.Y = 0;
        }
        else
        {
            _isDraggingScratchpad = false;
        }
    }

    private void OnScratchpadDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement handle)
        {
            _isDraggingScratchpad = true;
            _scratchpadDragStart = e.GetPosition(ExamRootGrid);
            _scratchpadStartOffset = new Point(ScratchpadTransform.X, ScratchpadTransform.Y);
            handle.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnScratchpadDragMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingScratchpad) return;
        ApplyClampedDrag(ScratchpadFloatingPanel, ScratchpadTransform, _scratchpadDragStart, _scratchpadStartOffset, e.GetPosition(ExamRootGrid));
    }

    private void OnScratchpadDragMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingScratchpad && sender is UIElement handle)
        {
            _isDraggingScratchpad = false;
            handle.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void OnScratchpadDragLostCapture(object sender, MouseEventArgs e) => _isDraggingScratchpad = false;

    private void ApplyClampedDrag(FrameworkElement panel, TranslateTransform transform, Point dragStart, Point startOffset, Point currentPos)
    {
        double dx = currentPos.X - dragStart.X;
        double dy = currentPos.Y - dragStart.Y;

        double maxX = Math.Max(0, (ExamRootGrid.ActualWidth - panel.ActualWidth) / 2.0 - 8.0);
        double maxY = Math.Max(0, (ExamRootGrid.ActualHeight - panel.ActualHeight) / 2.0 - 8.0);

        transform.X = Math.Clamp(startOffset.X + dx, -maxX, maxX);
        transform.Y = Math.Clamp(startOffset.Y + dy, -maxY, maxY);
    }

    private void OnEraseScratchpadClicked(object sender, RoutedEventArgs e)
    {
        ScratchpadInkCanvas.Strokes.Clear();
    }
}
