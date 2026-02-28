using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using System;
using System.Collections.Generic;
using System.Text;

namespace SkorpFiles.Spectacle.WinUI.Converters
{
    public class HalfMinSizeConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            if (value is double width)
            {
                var root = parameter as FrameworkElement;
                if (root != null)
                {
                    var min = Math.Min(root.ActualWidth, root.ActualHeight);
                    return min / 2;
                }
            }

            return 0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
            => throw new NotImplementedException();
    }
}
