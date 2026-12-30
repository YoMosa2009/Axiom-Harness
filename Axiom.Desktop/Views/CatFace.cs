using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Malx_AI;

namespace Axiom.Desktop.Views;

/// <summary>The cat on its lawn, in one of its moods. It keeps its own colours in every theme.</summary>
public sealed class CatFace : Control
{
    public static readonly StyledProperty<CatMood> MoodProperty = AvaloniaProperty.Register<CatFace, CatMood>(nameof(Mood));

    /// <summary>False where the lawn is already behind it.</summary>
    public static readonly StyledProperty<bool> HasLawnProperty = AvaloniaProperty.Register<CatFace, bool>(nameof(HasLawn), true);

    private static readonly IBrush Lawn = Brush.Parse(CatMoods.Lawn), Fur = Brush.Parse(CatMoods.Cat), Light = Brush.Parse(CatMoods.EyeLight);
    private static readonly Geometry Eyes = Geometry.Parse(CatMoods.Eyes);
    private static readonly Dictionary<CatMood, Geometry> Shapes = Enum.GetValues<CatMood>().ToDictionary(mood => mood, mood => (Geometry)Geometry.Parse("F0 " + CatMoods.Shape(mood)));

    static CatFace()
    {
        AffectsRender<CatFace>(MoodProperty, HasLawnProperty);
        AutomationProperties.AccessibilityViewProperty.OverrideDefaultValue<CatFace>(AccessibilityView.Raw); // What it stands on has the words.
    }

    public CatMood Mood { get => GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
    public bool HasLawn { get => GetValue(HasLawnProperty); set => SetValue(HasLawnProperty, value); }

    public override void Render(DrawingContext context)
    {
        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (HasLawn)
            context.DrawRectangle(Lawn, null, new RoundedRect(new Rect(0, 0, side, side), side * 0.22));
        // On its lawn the cat keeps a margin, as in the app's icon.
        double cat = HasLawn ? side * 0.84 : side, scale = cat / 64, edge = (side - cat) / 2;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(edge, edge)))
        {
            context.DrawGeometry(Light, null, Eyes);
            context.DrawGeometry(Fur, null, Shapes[Mood]);
        }
    }
}
