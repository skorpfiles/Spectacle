using System;
using System.Globalization;
using System.Windows.Data;

namespace SkorpFiles.Spectacle.App.Converters
{
    public class IsPlayingToIconPathConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool isPlayFlag)
            {
                return isPlayFlag ? "/Pics/pause_4153164 white.png" : "/Pics/play_4153150 white.png";
            }

            return "/Pics/play_4153150 white.png";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
