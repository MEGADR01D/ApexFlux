using System.Windows;
using System.Windows.Media;
using PadForge.Engine.ApexFlux;

namespace PadForge.ViewModels
{
    public sealed class ApexFluxWeaponCategoryItem
    {
        public ApexFluxWeaponClass? Category { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public bool IsSelectable { get; init; }

        public static ApexFluxWeaponCategoryItem Header(string title) => new()
        {
            Category = null,
            DisplayName = $"── {title} ──",
            IsSelectable = false,
        };

        public static ApexFluxWeaponCategoryItem Entry(ApexFluxWeaponClass cls, string label) => new()
        {
            Category = cls,
            DisplayName = label,
            IsSelectable = true,
        };
    }

    public sealed class ApexFluxIdLabelItem
    {
        public string Id { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public Geometry VectorIcon { get; init; }
        public ImageSource CustomImage { get; init; }
        public Visibility HasCustomImageVisibility => CustomImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HasVectorIconVisibility => CustomImage == null && VectorIcon != null && !VectorIcon.IsEmpty()
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public sealed class ApexFluxLoadoutSlotItem
    {
        public string WeaponId { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string CategoryBadge { get; init; } = string.Empty;
        public Geometry VectorIcon { get; init; }
        public ImageSource CustomImage { get; init; }
        public Visibility HasCustomImageVisibility => CustomImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HasVectorIconVisibility => CustomImage == null && VectorIcon != null && !VectorIcon.IsEmpty()
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}
