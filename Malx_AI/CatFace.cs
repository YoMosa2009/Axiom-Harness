using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Malx_AI
{
    /// <summary>The cat on its lawn, in one of its moods. It keeps its own colours in every theme.</summary>
    public sealed class CatFace : FrameworkElement
    {
        public static readonly DependencyProperty MoodProperty = DependencyProperty.Register(nameof(Mood), typeof(CatMood), typeof(CatFace),
            new FrameworkPropertyMetadata(CatMood.Ready, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>False where the lawn is already behind it.</summary>
        public static readonly DependencyProperty HasLawnProperty = DependencyProperty.Register(nameof(HasLawn), typeof(bool), typeof(CatFace),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly Brush Lawn = Paint(CatMoods.Lawn), Fur = Paint(CatMoods.Cat), Light = Paint(CatMoods.EyeLight);
        private static readonly Geometry Eyes = Geometry.Parse(CatMoods.Eyes);
        private static readonly Dictionary<CatMood, Geometry> Shapes = Enum.GetValues<CatMood>().ToDictionary(mood => mood, mood => Geometry.Parse("F0 " + CatMoods.Shape(mood)));

        public CatMood Mood { get => (CatMood)GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
        public bool HasLawn { get => (bool)GetValue(HasLawnProperty); set => SetValue(HasLawnProperty, value); }

        internal static Brush Paint(string colour)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
            brush.Freeze();
            return brush;
        }

        protected override void OnRender(DrawingContext context)
        {
            double side = Math.Min(ActualWidth, ActualHeight);
            if (HasLawn)
                context.DrawRoundedRectangle(Lawn, null, new Rect(0, 0, side, side), side * 0.22, side * 0.22);
            // On its lawn the cat keeps a margin, as in the app's icon.
            double cat = HasLawn ? side * 0.84 : side, scale = cat / 64, edge = (side - cat) / 2;
            context.PushTransform(new MatrixTransform(scale, 0, 0, scale, edge, edge));
            context.DrawGeometry(Light, null, Eyes);
            context.DrawGeometry(Fur, null, Shapes[Mood]);
            context.Pop();
        }
    }
}
