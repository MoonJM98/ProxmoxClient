using Avalonia.Data;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>
///     글자 배율을 따르는 글자 크기 — FontSize="{v:Font 11}". 데이터 템플릿 안의 {DynamicResource Font11} 은
///     스타일(TextBlock.subtle 등)이 정한 크기에 지므로, 그것을 바꿀 때 쓴다.
/// </summary>
public sealed class FontExtension(int size)
{
    public BindingBase ProvideValue(IServiceProvider services) => TextScale.Font(size);
}

/// <summary>글자와 함께 커지는 폭·높이 — Width="{v:Size 14}". <see cref="FontExtension" /> 과 같은 까닭으로 쓴다.</summary>
public sealed class SizeExtension(int size)
{
    public BindingBase ProvideValue(IServiceProvider services) => TextScale.Size(size);
}
