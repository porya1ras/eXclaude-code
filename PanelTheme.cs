using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace StudioBridge
{
    /// <summary>Brushes derived from the active Visual Studio theme, and the control styles that use them.</summary>
    internal static class PanelTheme
    {
        internal static readonly FontFamily CodeFont = new FontFamily("Cascadia Mono, Consolas, Courier New");

        internal static void AddStyles(ResourceDictionary resources)
        {
            resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));
        }

        internal static void ApplyColors(ResourceDictionary resources)
        {
            var back = Themed(EnvironmentColors.ToolWindowBackgroundColorKey);
            var text = Themed(EnvironmentColors.ToolWindowTextColorKey);
            bool dark = back.R * 0.299 + back.G * 0.587 + back.B * 0.114 < 128;
            var accent = dark ? Color.FromRgb(0xD9, 0x77, 0x57) : Color.FromRgb(0xC6, 0x61, 0x3F);
            Set("Sb.Back", back);
            Set("Sb.Text", text);
            Set("Sb.Muted", Mix(back, text, 0.62));
            Set("Sb.Border", Mix(back, text, 0.16));
            Set("Sb.Body", Mix(back, text, 0.84));
            var input = dark ? Mix(back, text, 0.06) : Colors.White;
            Set("Sb.Input", input);
            Set("Sb.Bubble", Mix(back, text, dark ? 0.1 : 0.06));
            Set("Sb.Hover", Mix(back, text, 0.12));
            Set("Sb.Code", Mix(back, text, dark ? 0.08 : 0.05));
            Set("Sb.Menu", dark ? Mix(back, text, 0.07) : Colors.White);
            Set("Sb.Accent", accent);
            Set("Sb.AccentHover", Mix(accent, text, 0.15));
            Set("Sb.AccentTint", Mix(input, accent, dark ? 0.2 : 0.14));
            Set("Sb.AccentSoft", Mix(input, accent, 0.7));
            Set("Sb.Plan", dark ? Color.FromRgb(0x6C, 0xA8, 0xE8) : Color.FromRgb(0x1F, 0x6F, 0xBF));
            Set("Sb.Track", Mix(back, text, 0.24));
            Set("Sb.Effort", dark ? Color.FromRgb(0x2A, 0x8F, 0xEB) : Color.FromRgb(0x00, 0x5F, 0xB8));
            Set("Sb.Ultracode", dark ? Color.FromRgb(0xB1, 0x80, 0xD7) : Color.FromRgb(0x65, 0x2D, 0x90));
            var added = dark ? Color.FromRgb(0x5D, 0xB8, 0x72) : Color.FromRgb(0x2E, 0x8B, 0x45);
            var removed = dark ? Color.FromRgb(0xE0, 0x6C, 0x62) : Color.FromRgb(0xC9, 0x3C, 0x32);
            Set("Sb.Good", added);
            Set("Sb.AddedText", dark ? added : Color.FromRgb(0x1A, 0x7F, 0x37));
            Set("Sb.RemovedText", dark ? removed : Color.FromRgb(0xB0, 0x1E, 0x1E));
            Set("Sb.Added", Mix(back, added, 0.2));
            Set("Sb.Removed", Mix(back, removed, 0.2));
            Set("Sb.Error", dark ? Color.FromRgb(0xF4, 0x87, 0x71) : Color.FromRgb(0xB4, 0x23, 0x18));

            // Replies fade out below the message that stays at the top.
            var fade = new LinearGradientBrush(back, Color.FromArgb(0, back.R, back.G, back.B), 90);
            fade.Freeze();
            resources["Sb.Fade"] = fade;

            void Set(string key, Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                resources[key] = brush;
            }
        }

        private static Color Themed(ThemeResourceKey key)
        {
            var color = VSColorTheme.GetThemedColor(key);
            return Color.FromRgb(color.R, color.G, color.B);
        }

        private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
            (byte)(from.R + (to.R - from.R) * amount),
            (byte)(from.G + (to.G - from.G) * amount),
            (byte)(from.B + (to.B - from.B) * amount));

        private const string Styles = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='Sb.Focus'>
    <Setter Property='Control.Template'><Setter.Value><ControlTemplate>
      <Rectangle Margin='-1' RadiusX='6' RadiusY='6' StrokeThickness='1' Stroke='{DynamicResource Sb.Accent}' />
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <ControlTemplate x:Key='Sb.ButtonTemplate' TargetType='ButtonBase'>
    <Border x:Name='Box' CornerRadius='5' Background='{TemplateBinding Background}'
            BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'>
      <ContentPresenter Margin='{TemplateBinding Padding}' VerticalAlignment='Center'
                        HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' />
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Box' Property='Opacity' Value='0.4' /></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='Button'>
    <Setter Property='Template' Value='{StaticResource Sb.ButtonTemplate}' />
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='BorderBrush' Value='{DynamicResource Sb.Border}' />
    <Setter Property='BorderThickness' Value='1' />
    <Setter Property='Padding' Value='10,3,10,4' />
    <Setter Property='Margin' Value='0,0,6,0' />
    <Setter Property='FocusVisualStyle' Value='{StaticResource Sb.Focus}' />
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{DynamicResource Sb.Hover}' /></Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='Sb.Primary' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Foreground' Value='White' />
    <Setter Property='Background' Value='{DynamicResource Sb.Accent}' />
    <Setter Property='BorderThickness' Value='0' />
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{DynamicResource Sb.AccentHover}' /></Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='Sb.Icon' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Foreground' Value='{DynamicResource Sb.Muted}' />
    <Setter Property='BorderThickness' Value='0' />
    <Setter Property='Padding' Value='0' />
    <Setter Property='Margin' Value='0' />
    <Setter Property='Width' Value='26' />
    <Setter Property='Height' Value='26' />
  </Style>

  <Style x:Key='Sb.Send' TargetType='Button' BasedOn='{StaticResource Sb.Icon}'>
    <Setter Property='Foreground' Value='White' />
    <Setter Property='Background' Value='{DynamicResource Sb.Accent}' />
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
      <Border CornerRadius='6' Background='{TemplateBinding Background}'>
        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' />
      </Border>
    </ControlTemplate></Setter.Value></Setter>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{DynamicResource Sb.AccentHover}' /></Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter Property='Background' Value='{DynamicResource Sb.AccentTint}' />
        <Setter Property='Foreground' Value='{DynamicResource Sb.AccentSoft}' />
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='Sb.Small' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Foreground' Value='{DynamicResource Sb.Muted}' />
    <Setter Property='BorderThickness' Value='0' />
    <Setter Property='FontSize' Value='11' />
    <Setter Property='Padding' Value='6,1,6,2' />
    <Setter Property='Margin' Value='0' />
  </Style>

  <Style x:Key='Sb.Chip' TargetType='Button' BasedOn='{StaticResource Sb.Small}'>
    <Setter Property='FontSize' Value='12' />
    <Setter Property='Height' Value='26' />
  </Style>

  <Style x:Key='Sb.Option' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='HorizontalContentAlignment' Value='Stretch' />
    <Setter Property='Padding' Value='10,5,10,6' />
    <Setter Property='Margin' Value='0,0,0,5' />
  </Style>

  <ControlTemplate x:Key='Sb.TextTemplate' TargetType='TextBoxBase'>
    <!-- The text box applies its padding to this part itself. -->
    <Border Background='{TemplateBinding Background}'>
      <ScrollViewer x:Name='PART_ContentHost' Focusable='False' />
    </Border>
  </ControlTemplate>
  <Style TargetType='TextBox'>
    <Setter Property='Template' Value='{StaticResource Sb.TextTemplate}' />
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='CaretBrush' Value='{DynamicResource Sb.Text}' />
    <Setter Property='SelectionBrush' Value='{DynamicResource Sb.Accent}' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='BorderThickness' Value='0' />
    <Setter Property='Padding' Value='0' />
    <Setter Property='FocusVisualStyle' Value='{x:Null}' />
  </Style>
  <Style TargetType='RichTextBox'>
    <Setter Property='Template' Value='{StaticResource Sb.TextTemplate}' />
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='SelectionBrush' Value='{DynamicResource Sb.Accent}' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='BorderThickness' Value='0' />
    <Setter Property='Padding' Value='0' />
    <Setter Property='FocusVisualStyle' Value='{x:Null}' />
  </Style>

  <Style x:Key='Sb.ScrollPage' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False' />
    <Setter Property='IsTabStop' Value='False' />
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent' /></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='Sb.ScrollThumb' TargetType='Thumb'>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'>
      <Border Background='Transparent'><Border x:Name='Bar' Margin='2' CornerRadius='3' Background='{DynamicResource Sb.Muted}' Opacity='0.45' /></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bar' Property='Opacity' Value='0.8' /></Trigger>
        <Trigger Property='IsDragging' Value='True'><Setter TargetName='Bar' Property='Opacity' Value='0.8' /></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='10' />
    <Setter Property='MinWidth' Value='0' />
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
      <Track x:Name='PART_Track' IsDirectionReversed='True'>
        <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource Sb.ScrollPage}' Command='ScrollBar.PageUpCommand' /></Track.DecreaseRepeatButton>
        <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource Sb.ScrollPage}' Command='ScrollBar.PageDownCommand' /></Track.IncreaseRepeatButton>
        <Track.Thumb><Thumb Style='{StaticResource Sb.ScrollThumb}' MinHeight='24' /></Track.Thumb>
      </Track>
    </ControlTemplate></Setter.Value></Setter>
    <Style.Triggers><Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0' /></Trigger><Trigger Property='Orientation' Value='Horizontal'>
      <Setter Property='Width' Value='Auto' />
      <Setter Property='Height' Value='10' />
      <Setter Property='MinHeight' Value='0' />
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
        <Track x:Name='PART_Track'>
          <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource Sb.ScrollPage}' Command='ScrollBar.PageLeftCommand' /></Track.DecreaseRepeatButton>
          <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource Sb.ScrollPage}' Command='ScrollBar.PageRightCommand' /></Track.IncreaseRepeatButton>
          <Track.Thumb><Thumb Style='{StaticResource Sb.ScrollThumb}' MinWidth='24' /></Track.Thumb>
        </Track>
      </ControlTemplate></Setter.Value></Setter>
    </Trigger></Style.Triggers>
  </Style>

  <Style x:Key='Sb.Row' TargetType='ListBoxItem'>
    <Setter Property='Focusable' Value='False' />
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='HorizontalContentAlignment' Value='Stretch' />
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
      <Border x:Name='Row' Padding='8,4' CornerRadius='5' Background='Transparent'><ContentPresenter /></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Sb.Hover}' /></Trigger>
        <Trigger Property='IsSelected' Value='True'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Sb.Hover}' /></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='Sb.DiffRow' TargetType='ListBoxItem'>
    <Setter Property='Focusable' Value='False' />
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
      <Border x:Name='Row' Background='Transparent' Padding='6,0,10,0'><StackPanel Orientation='Horizontal'>
        <TextBlock Text='{Binding Number}' Width='34' TextAlignment='Right' Foreground='{DynamicResource Sb.Muted}' Opacity='0.7' />
        <TextBlock Text='{Binding Sign}' Width='18' TextAlignment='Center' Foreground='{DynamicResource Sb.Muted}' />
        <TextBlock Text='{Binding Text}' />
      </StackPanel></Border>
      <ControlTemplate.Triggers>
        <DataTrigger Binding='{Binding Sign}' Value='+'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Sb.Added}' /></DataTrigger>
        <DataTrigger Binding='{Binding Sign}' Value='-'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Sb.Removed}' /></DataTrigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ListBox'>
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='BorderThickness' Value='0' />
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='FocusVisualStyle' Value='{x:Null}' />
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBox'>
      <ScrollViewer Focusable='False' CanContentScroll='True' Background='{TemplateBinding Background}'
                    HorizontalScrollBarVisibility='{TemplateBinding ScrollViewer.HorizontalScrollBarVisibility}'
                    VerticalScrollBarVisibility='Auto'><ItemsPresenter /></ScrollViewer>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
    }
}
