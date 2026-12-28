using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RogBrightness;

public partial class AppPickerDialog : Window
{
    private readonly List<string> _allApps;
    public string? SelectedExe { get; private set; }

    public AppPickerDialog(List<string> apps)
    {
        InitializeComponent();
        _allApps = apps;
        RefreshList("");
    }

    private void RefreshList(string query)
    {
        var q = query.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allApps
            : _allApps.Where(a => a.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        LstApps.ItemsSource = filtered;
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshList(TxtSearch.Text);

    private void LstApps_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LstApps.SelectedItem is string s)
        {
            SelectedExe = s;
            DialogResult = true;
            Close();
        }
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        if (LstApps.SelectedItem is string s)
        {
            SelectedExe = s;
            DialogResult = true;
            Close();
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
