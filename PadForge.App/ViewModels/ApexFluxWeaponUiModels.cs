using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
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
        private string _selectedWeaponId;
        private readonly Action<int, string> _onWeaponChanged;

        public ApexFluxLoadoutSlotItem(
            int slotIndex,
            ApexFluxWeaponClass category,
            string categoryBadge,
            string selectedWeaponId,
            IReadOnlyList<ApexFluxIdLabelItem> choices,
            bool canMoveLeft,
            bool canMoveRight,
            Action<int, string> onWeaponChanged)
        {
            SlotIndex = slotIndex;
            Category = category;
            CategoryBadge = categoryBadge;
            _selectedWeaponId = selectedWeaponId ?? string.Empty;
            Choices = choices;
            CanMoveLeft = canMoveLeft;
            CanMoveRight = canMoveRight;
            _onWeaponChanged = onWeaponChanged;
        }

        public int SlotIndex { get; }
        public ApexFluxWeaponClass Category { get; }
        public string CategoryBadge { get; }
        public IReadOnlyList<ApexFluxIdLabelItem> Choices { get; }
        public bool CanMoveLeft { get; }
        public bool CanMoveRight { get; }

        public string SelectedWeaponId
        {
            get => _selectedWeaponId;
            set
            {
                if (string.Equals(_selectedWeaponId, value, StringComparison.OrdinalIgnoreCase)) return;
                _selectedWeaponId = value ?? string.Empty;
                _onWeaponChanged?.Invoke(SlotIndex, _selectedWeaponId);
            }
        }
    }

    public sealed class ApexFluxSwapRuleItem
    {
        private ApexFluxSwapRuleMode _mode;
        private ApexFluxWeaponClass _targetCategory;
        private readonly Action<string, ApexFluxSwapRuleMode, ApexFluxWeaponClass> _onUpdated;

        public ApexFluxSwapRuleItem(
            string ruleId,
            string comboDisplay,
            string captureButtonText,
            ApexFluxSwapRuleMode mode,
            ApexFluxWeaponClass targetCategory,
            Action<string, ApexFluxSwapRuleMode, ApexFluxWeaponClass> onUpdated)
        {
            RuleId = ruleId;
            ComboDisplay = comboDisplay;
            CaptureButtonText = captureButtonText;
            _mode = mode;
            _targetCategory = targetCategory;
            _onUpdated = onUpdated;
        }

        public string RuleId { get; }
        public string ComboDisplay { get; }
        public string CaptureButtonText { get; }

        public ApexFluxSwapRuleMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                _onUpdated?.Invoke(RuleId, _mode, _targetCategory);
            }
        }

        public ApexFluxWeaponClass TargetCategory
        {
            get => _targetCategory;
            set
            {
                if (_targetCategory == value) return;
                _targetCategory = value;
                _onUpdated?.Invoke(RuleId, _mode, _targetCategory);
            }
        }

        public Visibility TargetCategoryVisibility =>
            _mode == ApexFluxSwapRuleMode.CycleLoadout ? Visibility.Collapsed : Visibility.Visible;
    }

    public sealed class ApexFluxTempCalibrationItem
    {
        private string _editName;
        private readonly Action<string, bool, string> _onSave;
        private readonly Action<string, bool> _onDiscard;

        public ApexFluxTempCalibrationItem(
            string id,
            bool isLoadout,
            string badgeText,
            string initialName,
            string expiryText,
            Action<string, bool, string> onSave,
            Action<string, bool> onDiscard)
        {
            Id = id;
            IsLoadout = isLoadout;
            BadgeText = badgeText;
            _editName = initialName ?? string.Empty;
            ExpiryText = expiryText ?? string.Empty;
            _onSave = onSave;
            _onDiscard = onDiscard;
        }

        public string Id { get; }
        public bool IsLoadout { get; }
        public string BadgeText { get; }
        public string ExpiryText { get; }

        public string EditName
        {
            get => _editName;
            set => _editName = value ?? string.Empty;
        }

        public RelayCommand SaveCommand => _saveCmd ??= new RelayCommand(() => _onSave?.Invoke(Id, IsLoadout, EditName));
        private RelayCommand _saveCmd;

        public RelayCommand DiscardCommand => _discardCmd ??= new RelayCommand(() => _onDiscard?.Invoke(Id, IsLoadout));
        private RelayCommand _discardCmd;
    }
}
