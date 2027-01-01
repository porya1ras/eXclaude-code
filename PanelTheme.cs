using System.Windows;
using System.Windows.Controls.Primitives;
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
        internal static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        internal static void AddStyles(ResourceDictionary resources)
        {
            resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));
            if (Application.Current?.TryFindResource(VsResourceKeys.ScrollBarStyleKey) is Style scrollBar)
                resources[typeof(ScrollBar)] = scrollBar;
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
            Set("Sb.Border", Mix(back, text, 0.2));
            Set("Sb.Input", Mix(back, text, 0.05));
            Set("Sb.Hover", Mix(back, text, 0.12));
            Set("Sb.Code", Mix(back, text, 0.08));
            Set("Sb.Menu", Mix(back, text, 0.07));
            Set("Sb.Accent", accent);
            Set("Sb.AccentHover", Mix(accent, text, 0.15));
            Set("Sb.AccentTint", Mix(back, accent, 0.2));
            Set("Sb.Error", dark ? Color.FromRgb(0xF4, 0x87, 0x71) : Color.FromRgb(0xB4, 0x23, 0x18));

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
    <Setter Property='FontFamily' Value='Segoe Fluent Icons, Segoe MDL2 Assets' />
    <Setter Property='FontSize' Value='13' />
    <Setter Property='TextOptions.TextRenderingMode' Value='Grayscale' />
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
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{DynamicResource Sb.AccentHover}' /></Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='Sb.Small' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Foreground' Value='{DynamicResource Sb.Muted}' />
    <Setter Property='BorderThickness' Value='0' />
    <Setter Property='FontSize' Value='11' />
    <Setter Property='Padding' Value='6,1,6,2' />
    <Setter Property='Margin' Value='0' />
  </Style>

  <Style x:Key='Sb.MenuItem' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='BorderThickness' Value='0' />
    <Setter Property='HorizontalContentAlignment' Value='Left' />
    <Setter Property='Padding' Value='10,5,24,6' />
    <Setter Property='Margin' Value='0' />
  </Style>

  <Style TargetType='ToggleButton'>
    <Setter Property='Template' Value='{StaticResource Sb.ButtonTemplate}' />
    <Setter Property='Foreground' Value='{DynamicResource Sb.Muted}' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='BorderBrush' Value='Transparent' />
    <Setter Property='BorderThickness' Value='1' />
    <Setter Property='FontSize' Value='12' />
    <Setter Property='Padding' Value='7,2,7,3' />
    <Setter Property='Margin' Value='2,0,0,0' />
    <Setter Property='VerticalAlignment' Value='Center' />
    <Setter Property='FocusVisualStyle' Value='{StaticResource Sb.Focus}' />
    <Setter Property='ToolTipService.ShowOnDisabled' Value='True' />
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{DynamicResource Sb.Hover}' /></Trigger>
      <Trigger Property='IsChecked' Value='True'>
        <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
        <Setter Property='Background' Value='{DynamicResource Sb.AccentTint}' />
        <Setter Property='BorderBrush' Value='{DynamicResource Sb.Accent}' />
      </Trigger>
    </Style.Triggers>
  </Style>

  <ControlTemplate x:Key='Sb.TextTemplate' TargetType='TextBoxBase'>
    <Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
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

  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>
      <Border x:Name='Row' Padding='8,4' CornerRadius='4' Background='Transparent'><ContentPresenter /></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Row' Property='Background' Value='{DynamicResource Sb.Hover}' /></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource Sb.Text}' />
    <Setter Property='FocusVisualStyle' Value='{StaticResource Sb.Focus}' />
    <Setter Property='ItemTemplate'><Setter.Value><DataTemplate>
      <TextBlock Text='{Binding Title}' TextTrimming='CharacterEllipsis' />
    </DataTemplate></Setter.Value></Setter>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'>
      <Grid x:Name='Root'>
        <ToggleButton Focusable='False' ClickMode='Press' Margin='0' ToolTip='Conversation history'
                      IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
          <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>
            <Border x:Name='Box' Background='Transparent' CornerRadius='5' />
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='Background' Value='{DynamicResource Sb.Hover}' /></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></ToggleButton.Template>
        </ToggleButton>
        <Grid IsHitTestVisible='False' Margin='8,4' HorizontalAlignment='Left'>
          <Grid.ColumnDefinitions><ColumnDefinition /><ColumnDefinition Width='Auto' /></Grid.ColumnDefinitions>
          <ContentPresenter Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                            VerticalAlignment='Center' TextElement.FontWeight='SemiBold' />
          <TextBlock Grid.Column='1' Text='&#xE70D;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='9'
                     Margin='7,2,0,0' VerticalAlignment='Center' Foreground='{DynamicResource Sb.Muted}' />
        </Grid>
        <Popup x:Name='PART_Popup' Placement='Bottom' VerticalOffset='2' AllowsTransparency='True' Focusable='False'
               IsOpen='{TemplateBinding IsDropDownOpen}'>
          <Border Background='{DynamicResource Sb.Menu}' BorderBrush='{DynamicResource Sb.Border}' BorderThickness='1'
                  CornerRadius='6' Padding='4' MinWidth='220' MaxWidth='380' MaxHeight='340'>
            <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'><ItemsPresenter /></ScrollViewer>
          </Border>
        </Popup>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Root' Property='Opacity' Value='0.5' /></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
    }
}
