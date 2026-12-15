using System;
using System.Windows;
using AutoClicker.Native;

namespace AutoClicker.Views;

/// <summary>
/// Kleiner, modaler Dialog zur Eingabe eines Namens (z. B. neues Profil oder umbenennen).
/// Wird ausschließlich über das statische <see cref="Ask"/> benutzt.
/// </summary>
public partial class NameDialog : Window
{
    /// <summary>
    /// Privater Konstruktor – erzeugt werden Instanzen nur über <see cref="Ask"/>.
    /// </summary>
    private NameDialog(Window owner, string title, string prompt, string initialText)
    {
        InitializeComponent();

        Owner = owner;
        Title = title;
        PromptText.Text = prompt;
        InputBox.Text = initialText;

        // Dunkle Titelleiste (intern wird das HWND bei Bedarf erzeugt).
        WindowTheme.ApplyDarkTitleBar(this);

        Loaded += OnLoaded;
    }

    /// <summary>
    /// Zeigt den Namens-Dialog modal an.
    /// </summary>
    /// <param name="owner">Elternfenster (Dialog wird zentriert darüber geöffnet).</param>
    /// <param name="title">Fenstertitel, z. B. "Neues Profil".</param>
    /// <param name="prompt">Beschriftung über dem Eingabefeld.</param>
    /// <param name="initialText">Vorbelegung des Eingabefelds (z. B. der alte Name).</param>
    /// <returns>Der getrimmte Name oder null bei Abbruch bzw. leerer Eingabe.</returns>
    public static string? Ask(Window owner, string title, string prompt, string initialText)
    {
        var dialog = new NameDialog(owner, title, prompt, initialText);

        // ShowDialog() liefert true nur, wenn OK geklickt (oder Enter gedrückt) wurde.
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        // Leere bzw. nur aus Leerzeichen bestehende Eingabe zählt als Abbruch.
        var name = dialog.InputBox.Text.Trim();
        return name.Length > 0 ? name : null;
    }

    /// <summary>Beim ersten Anzeigen: Cursor ins Eingabefeld und Inhalt markieren.</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        InputBox.Focus();
        InputBox.SelectAll();
    }

    /// <summary>OK (Klick oder Enter, dank IsDefault): Eingabe übernehmen und Dialog schließen.</summary>
    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        // DialogResult = true schließt den Dialog; Ask() wertet das Ergebnis aus.
        DialogResult = true;
    }
}
