using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using QiyasSimulator.App.ViewModels;

namespace QiyasSimulator.App.Views.Exam;

public partial class ExamShellView : UserControl
{
    private ExamKioskViewModel? _boundVm;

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

    private void OnFormulasDragDelta(object sender, DragDeltaEventArgs e)
    {
        FormulasTransform.X -= e.HorizontalChange; // RTL horizontal axis inversion
        FormulasTransform.Y += e.VerticalChange;
    }

    private void OnScratchpadDragDelta(object sender, DragDeltaEventArgs e)
    {
        ScratchpadTransform.X -= e.HorizontalChange;
        ScratchpadTransform.Y += e.VerticalChange;
    }

    private void OnEraseScratchpadClicked(object sender, RoutedEventArgs e)
    {
        ScratchpadInkCanvas.Strokes.Clear();
    }
}
