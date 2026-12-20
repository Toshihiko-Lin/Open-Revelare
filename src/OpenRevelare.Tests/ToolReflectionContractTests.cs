using System.Reflection;
using Avalonia.Controls;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using OpenRevelare.Presentation;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ToolReflectionContractTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    [Fact]
    public void PreviewBenchmark_can_invoke_canonical_fallback_encoder()
    {
        var method = typeof(MainViewModel).GetMethod("EncodeCanonicalFallbackSrgb",
            BindingFlags.NonPublic | BindingFlags.Static);

        AssertSignature(method, typeof(ImageBuffer), typeof(PresentationScene));
    }

    [Fact]
    public void ImportBenchmark_can_save_render_trace_summary()
    {
        var type = typeof(MainViewModel).Assembly.GetType("OpenRevelare.Gui.Services.RenderTrace");
        Assert.NotNull(type);
        var method = type.GetMethod("SaveSummary");

        AssertSignature(method, typeof(void));
        Assert.True(method!.IsStatic);
    }

    [Theory]
    [InlineData(typeof(MainViewModel), "_reordering", typeof(bool), true)]
    [InlineData(typeof(MainViewModel), "_currentFrame", typeof(RollFrame), true)]
    [InlineData(typeof(MainViewModel), "_paramsLoaded", typeof(bool), true)]
    [InlineData(typeof(MainViewModel), "_previewWorking", typeof(WorkingFrame), false)]
    [InlineData(typeof(MainWindow), "_bannerHintDismissed", typeof(bool), true)]
    [InlineData(typeof(PreferencesDialog), "_backend", typeof(ComboBox), false)]
    [InlineData(typeof(PreferencesDialog), "_theme", typeof(ComboBox), false)]
    [InlineData(typeof(PreferencesDialog), "_language", typeof(ComboBox), false)]
    public void GuiAuditPreview_can_access_fields(Type type, string name, Type fieldType, bool writesField)
    {
        var field = type.GetField(name, NonPublicInstance);

        Assert.NotNull(field);
        Assert.Equal(fieldType, field.FieldType);
        if (writesField)
            Assert.False(field.IsInitOnly);
    }

    [Fact]
    public void GuiAuditPreview_can_load_frame_params_and_apply_banner_visibility()
    {
        AssertSignature(typeof(MainViewModel).GetMethod("LoadParams", NonPublicInstance),
            typeof(void), typeof(FrameParams));
        AssertSignature(typeof(MainWindow).GetMethod("ApplyBannerVisibility", NonPublicInstance),
            typeof(void), typeof(bool));
    }

    private static void AssertSignature(MethodInfo? method, Type returnType, params Type[] parameterTypes)
    {
        Assert.NotNull(method);
        Assert.False(method.ContainsGenericParameters);
        Assert.Equal(returnType, method.ReturnType);
        Assert.Equal(parameterTypes, method.GetParameters().Select(parameter => parameter.ParameterType));
    }
}
