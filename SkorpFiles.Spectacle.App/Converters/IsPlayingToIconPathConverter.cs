using System.Globalization;
using System.Windows.Data;

namespace SkorpFiles.Spectacle.App.Converters
{
    public class IsPlayingToIconPathConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            const string playIconPath = "/Assets/Pics/play_4153150 white.png";
            const string pauseIconPath = "/Assets/Pics/pause_4153164 white.png";

            if (value is bool isPlayFlag)
            {
                return isPlayFlag ? pauseIconPath : playIconPath;
            }

            return string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
