using System;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Unverum
{
    /// <summary>
    /// Interaction logic for Download.xaml
    /// </summary>
    public partial class DownloadWindow : Window
    {
        /// <summary>True only if the user pressed Yes (closing the window declines).</summary>
        public bool Confirmed { get; private set; }
        public DownloadWindow(GameBananaAPIV4 record)
        {
            InitializeComponent();
            DownloadText.Text = $"{record.Title}\nSubmitted by {record.Owner.Name}";
            CachedImage.SetSource(Preview, record.Image);
        }
        public DownloadWindow(GameBananaRecord record)
        {
            InitializeComponent();
            DownloadText.Text = $"{record.Title}\nSubmitted by {record.Owner.Name}";
            CachedImage.SetSource(Preview, record.Image);
        }
        private void Yes_Click(object sender, RoutedEventArgs e)
        {
            Confirmed = true;
            Close();
        }
        private void No_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
