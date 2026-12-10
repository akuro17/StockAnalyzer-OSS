using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>What a column of the file is used for in the imported series. <see cref="None"/> is a column that is not imported (for example an adjusted close).</summary>
public enum UserSeriesColumnRole
{
    None,
    Date,
    Open,
    High,
    Low,
    Close,
    Volume,
}

/// <summary>One entry of the list above a table column: the role and the text shown for it.</summary>
public sealed record UserSeriesRoleChoice(UserSeriesColumnRole Role, string Label);

/// <summary>
/// One row of the table of the import dialog: one cell per column of the table. <paramref name="IsNameRow"/> marks the top row of a file that names its columns.
/// </summary>
public sealed record UserSeriesTableRow(int Line, IReadOnlyList<UserSeriesPreviewCell> Cells, bool IsValid, bool IsNameRow = false);

/// <summary>
/// One column of the table: a column of the file (or the generated date column) with the list above it that says what the column is used for, or a blank column.
/// <see cref="Index"/> is the zero-based column of the file; <see cref="GeneratedDateIndex"/> marks the column of generated dates and <see cref="BlankIndex"/> a blank one.
/// </summary>
public sealed class UserSeriesFileColumn : ObservableObject
{
    /// <summary>The index of the column that shows the dates generated from the start date (it is not a column of the file).</summary>
    public const int GeneratedDateIndex = -1;

    /// <summary>The index of a blank column: it fills the table when the file has fewer columns than a series has values.</summary>
    public const int BlankIndex = -2;

    private readonly Action<UserSeriesFileColumn, UserSeriesRoleChoice?>? _onChosen;
    private UserSeriesRoleChoice? _selectedRole;

    public UserSeriesFileColumn(
        int index, string heading, IReadOnlyList<UserSeriesRoleChoice> roles, Action<UserSeriesFileColumn, UserSeriesRoleChoice?>? onChosen, string nameInFile = "")
    {
        NameInFile = nameInFile;
        Index = index;
        Heading = heading;
        Roles = roles;
        _onChosen = onChosen;
    }

    /// <summary>The column of the file, or <see cref="GeneratedDateIndex"/>; for a JSON file the ordinal of the fixed value (Date 0 to Volume 5).</summary>
    public int Index { get; }

    /// <summary>The text above a column that has no list (the generated dates, a fixed JSON value); empty otherwise.</summary>
    public string Heading { get; }

    /// <summary>The name the file's top row gives the column, with a capital first letter; empty when the top row holds data. It is shown in the table, not above it.</summary>
    public string NameInFile { get; }

    /// <summary>The entries of the list above the column; empty when the column has no list.</summary>
    public IReadOnlyList<UserSeriesRoleChoice> Roles { get; }

    /// <summary>True when the column has a list above it.</summary>
    public bool HasRoleList => Roles.Count > 0;

    /// <summary>The entry chosen in the list. Choosing one tells the dialog; the dialog itself sets it without that call.</summary>
    public UserSeriesRoleChoice? SelectedRole
    {
        get => _selectedRole;
        set
        {
            if (Equals(_selectedRole, value)) return;
            _selectedRole = value;
            OnPropertyChanged();
            _onChosen?.Invoke(this, value);
        }
    }

    internal void ShowRole(UserSeriesRoleChoice? role)
    {
        if (Equals(_selectedRole, role)) return;
        _selectedRole = role;
        OnPropertyChanged(nameof(SelectedRole));
    }
}
