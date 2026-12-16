using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

public partial class BulkTagEditViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _bulkTagInput = string.Empty;

    public ObservableCollection<string> ExistingTags { get; }

    public BulkTagEditViewModel(IEnumerable<string> existingTags)
    {
        ExistingTags = new ObservableCollection<string>(existingTags ?? Enumerable.Empty<string>());
    }

    [RelayCommand]
    private void SelectTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;

        string normalizedTag = tag.Trim();
        if (string.IsNullOrWhiteSpace(BulkTagInput))
        {
            BulkTagInput = normalizedTag;
        }
        else
        {
            var existing = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ReadOnlySpan<char> token in new TagTokenEnumerator(BulkTagInput.AsSpan()))
            {
                string trimmed = token.ToString();
                if (seen.Add(trimmed))
                {
                    existing.Add(trimmed);
                }
            }

            if (seen.Add(normalizedTag))
            {
                existing.Add(normalizedTag);
                BulkTagInput = string.Join(", ", existing);
            }
        }
    }
}
