using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AuxForeverCompanion.App
{
    public partial class InfoDialog : Window
    {
        public InfoDialog(string title, string intro, string monoContent, string footnote = null)
        {
            InitializeComponent();
            Title = title;
            TitleText.Text = title.ToUpperInvariant();
            IntroText.Text = intro ?? string.Empty;

            if (string.IsNullOrEmpty(monoContent))
            {
                CodePanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                CodeBox.Text = monoContent;
            }

            if (!string.IsNullOrEmpty(footnote))
            {
                FootnoteText.Text = footnote;
                FootnoteText.Visibility = Visibility.Visible;
            }
        }

        public void AddActionButton(string label, Action onClick, bool accent = false)
        {
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(0, 0, 8, 4),
                Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A)),
                Foreground = new SolidColorBrush(accent ? Color.FromRgb(0xE5, 0xBE, 0x5B) : Color.FromRgb(0x5A, 0xA9, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                FontSize = 12
            };
            btn.Click += (s, e) => onClick();
            ActionPanel.Children.Add(btn);
        }

        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
