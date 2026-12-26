using System.Windows;
using System.Windows.Media.Imaging;

namespace RoboaEditor.Core;

/// <summary>여러 쪽으로 된 문서(PDF 등)를 쪽마다 그림으로 그려 주는 엔진.</summary>
public interface IDocumentRenderer : IPlugin
{
    /// <summary>문서를 연다. 백그라운드 스레드에서 불린다.</summary>
    IDocument Open(string path);
}

/// <summary>열린 문서. 모든 메서드는 백그라운드 스레드에서, 여러 스레드가 겹쳐서 불러도 된다.</summary>
public interface IDocument : IDisposable
{
    int PageCount { get; }

    /// <summary>쪽 크기. 단위는 WPF와 같은 1/96인치다.</summary>
    Size GetPageSize(int index);

    /// <summary>쪽 크기에 scale을 곱한 픽셀 크기로 그려서 Freeze된 그림으로 돌려준다.</summary>
    BitmapSource RenderPage(int index, double scale);
}

/// <summary>쪽에 보이는 글을 읽어 줄 수 있는 문서.</summary>
public interface IReadableDocument : IDocument
{
    /// <summary>쪽의 글을 줄마다 읽는다. 그림에서 글자를 알아본 것이라 틀린 글자가 섞일 수 있다.</summary>
    string ReadPage(int index);
}
