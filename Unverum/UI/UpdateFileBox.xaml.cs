using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using System.Media;

namespace Unverum.UI
{
    /// <summary>
    /// Interaction logic for UpdateFileBox.xaml
    /// </summary>
    public partial class UpdateFileBox : Window
    {
        /// <summary>The chosen file, all files, or none if the window was cancelled.</summary>
        public FileSelection Result { get; private set; } = FileSelection.None;
        public UpdateFileBox(List<GameBananaItemFile> files, string packageName, bool allowDownloadAll = true)
        {
            InitializeComponent();
            FileList.ItemsSource = files;
            TitleBox.Text = packageName;
            if (!allowDownloadAll)
                DownloadAllButton.Visibility = Visibility.Collapsed;
        }

        private void SelectButton_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            var item = button.DataContext as GameBananaItemFile;
            Result = FileSelection.Single(item);
            Close();
        }

        private void DownloadAll_Click(object sender, RoutedEventArgs e)
        {
            Result = FileSelection.All;
            Close();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {

        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}