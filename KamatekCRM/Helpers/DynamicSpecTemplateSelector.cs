using System;
using System.Windows;
using System.Windows.Controls;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Helpers
{
    /// <summary>
    /// Dinamik cihaz teknik alanlarını (Text / Choice / Bool) uygun WPF DataTemplate ile eşleştirir.
    /// </summary>
    public sealed class DynamicSpecTemplateSelector : DataTemplateSelector
    {
        public DataTemplate? TextTemplate { get; set; }
        public DataTemplate? ChoiceTemplate { get; set; }
        public DataTemplate? BoolTemplate { get; set; }

        public override DataTemplate? SelectTemplate(object item, DependencyObject container)
        {
            if (item is DynamicSpecFieldVm field)
            {
                if (string.Equals(field.FieldType, "Choice", StringComparison.OrdinalIgnoreCase))
                {
                    return ChoiceTemplate ?? TextTemplate;
                }

                if (string.Equals(field.FieldType, "Bool", StringComparison.OrdinalIgnoreCase))
                {
                    return BoolTemplate ?? TextTemplate;
                }
            }

            return TextTemplate ?? base.SelectTemplate(item, container);
        }
    }
}
