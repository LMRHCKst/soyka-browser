using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Soyka.Browser;
using Soyka.Core.Search;
using Soyka.Models;
using Soyka.Tabs;

namespace Soyka;

public partial class MainWindow
{
    // ================= адресная строка =================

    private void FocusAddress()
    {
        AddressBar.Focus();
        AddressBar.SelectAll();
    }

    private void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressFocused = true;
        _addressTyping = false;
        AddressPlaceholder.Visibility = Visibility.Collapsed;
        AddressBar.SelectAll();
        _suggestTimer.Stop();
        _suggestTimer.Start();
    }

    private void AddressBar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressFocused = false;
        _addressTyping = false;
        SuggestPopup.IsOpen = false;
        SyncAddressBar();
    }

    private void AddressBar_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateAddressPlaceholder();
        if (_suppressAddress) return;
        _addressTyping = true;
        _suggestTimer.Stop();
        _suggestTimer.Start();
    }

    /// <summary>Показывает адрес активной вкладки, не мешая пользователю печатать.</summary>
    private void SyncAddressBar()
    {
        var tab = _ws.Active;
        var text = tab is null ? "" : DisplayAddress(tab);
        if (string.Equals(AddressBar.Text, text, StringComparison.Ordinal)) return;

        _suppressAddress = true;
        AddressBar.Text = text;
        _suppressAddress = false;
        UpdateAddressPlaceholder();
    }

    private static string DisplayAddress(TabModel tab) =>
        tab.Url.StartsWith(Workspace.NewTabUrl, StringComparison.OrdinalIgnoreCase) ||
        tab.Url.StartsWith(Workspace.ReaderUrl, StringComparison.OrdinalIgnoreCase) ? "" : tab.DisplayUrl;

    private void UpdateAddressPlaceholder() =>
        AddressPlaceholder.Visibility = string.IsNullOrEmpty(AddressBar.Text) && !_addressFocused
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void AddressBar_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                CommitAddress();
                e.Handled = true;
                break;
            case Key.Escape:
                SuggestPopup.IsOpen = false;
                _addressTyping = false;
                _suppressAddress = true;
                AddressBar.Text = _ws.Active is null ? "" : DisplayAddress(_ws.Active);
                _suppressAddress = false;
                UpdateAddressPlaceholder();
                _ws.Active?.View.Focus();
                e.Handled = true;
                break;
            case Key.Down:
                MoveSuggestion(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSuggestion(-1);
                e.Handled = true;
                break;
            case Key.Tab:
                SuggestPopup.IsOpen = false;
                break;
        }
    }

    private void MoveSuggestion(int delta)
    {
        if (_suggestions.Count == 0) return;
        var index = SuggestList.SelectedIndex;
        index = index < 0 ? (delta > 0 ? 0 : _suggestions.Count - 1) : (index + delta + _suggestions.Count) % _suggestions.Count;
        SuggestList.SelectedIndex = index;
        SuggestList.ScrollIntoView(SuggestList.SelectedItem);
    }

    private void CommitAddress()
    {
        var text = AddressBar.Text.Trim();
        if (text.Length == 0) return;

        var target = (SuggestList.SelectedItem as Suggestion)?.Url;
        target ??= Omnibox.Resolve(text).Target;
        if (string.IsNullOrWhiteSpace(target)) return;

        SuggestPopup.IsOpen = false;
        _addressTyping = false;
        _ws.Navigate(target);
        _ws.Active?.View.Focus();
    }

    private void SuggestList_Click(object sender, MouseButtonEventArgs e)
    {
        if (SuggestList.SelectedItem is Suggestion suggestion)
        {
            _ws.Navigate(suggestion.Url);
            SuggestPopup.IsOpen = false;
            _ws.Active?.View.Focus();
        }
    }

    private async Task RebuildSuggestionsAsync()
    {
        var text = AddressBar.Text.Trim();
        _suggestions.Clear();
        SuggestList.SelectedIndex = -1;

        if (text.Length == 0 || !_addressFocused)
        {
            SuggestPopup.IsOpen = false;
            return;
        }

        var resolved = Omnibox.Resolve(text);
        if (resolved.IsUrl)
        {
            _suggestions.Add(new Suggestion(text, "перейти", resolved.Target, "\uE774", false));
        }
        else
        {
            _suggestions.Add(new Suggestion("Найти: " + text, "Яндекс", resolved.Target, "\uE721", true));
        }

        foreach (var item in _store.History(text, 6))
            _suggestions.Add(new Suggestion(string.IsNullOrWhiteSpace(item.Title) ? item.Url : item.Title,
                "история", item.Url, "\uE81C", false));

        foreach (var bookmark in _store.Bookmarks()
                     .Where(b => b.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                                 || b.Url.Contains(text, StringComparison.OrdinalIgnoreCase))
                     .Take(4))
            _suggestions.Add(new Suggestion(bookmark.Title, "закладка", bookmark.Url, "\uE734", false));

        if (!resolved.IsUrl && text.Length >= 2 && !text.StartsWith('!')
            && _store.Get("privacy.suggest", "1") == "1")
        {
            _suggestCts?.Cancel();
            _suggestCts = new CancellationTokenSource();
            var token = _suggestCts.Token;

            try
            {
                var remote = await _suggest.GetAsync(text, token);
                if (token.IsCancellationRequested) return;

                foreach (var item in remote.Take(6))
                {
                    _suggestions.Add(new Suggestion(item, "Яндекс",
                        string.Format(Omnibox.DefaultSearch, Uri.EscapeDataString(item)), "\uE721", true));
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        SuggestPopup.IsOpen = _addressFocused && _suggestions.Count > 0;
    }
}
