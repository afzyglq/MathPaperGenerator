using System.Windows;
using System.Windows.Documents;

namespace MathPaperGenerator.Editor;

public partial class DocumentPreviewWindow : Window
{
    public DocumentPreviewWindow()
    {
        InitializeComponent();
    }

    public DocumentPreviewWindow(FlowDocument doc) : this()
    {
        Loaded += (s, e) =>
        {
            PreviewViewer.Document = doc;
        };
    }
}
