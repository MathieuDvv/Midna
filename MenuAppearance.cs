using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Midna;

internal static class MenuAppearance
{
    private const string Modifiers = "Ctrl|Control|Contrôle|Strg|Shift|Maj(?:uscule)?|Umschalt|Alt(?:Gr)?|Option|Win(?:dows)?|Cmd|Command";
    private const string FunctionKey = @"F(?:2[0-4]|1[0-9]|[1-9])";
    private const string Key = @"Page[\p{Zs}]*Up|Page[\p{Zs}]*Down|Backspace|Delete|Suppr|Insert|Home|End|Enter|Entrée|Return|Escape|Esc|Tab|Space|Espace|Left|Right|Up|Down|[^\s]";
    private const string Stroke = @"(?:(?:(?:" + Modifiers + @")\s*\+\s*)+(?:" + FunctionKey + "|" + Key + ")|" + FunctionKey + ")";
    private static readonly Regex LabelShortcut = new(
        @"^(?<label>.+?)\s+(?<shortcut>" + Stroke + @"(?:(?:,\s*|\s+)" + Stroke + @")*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ModifierToken = new(
        @"(?<![\p{L}\p{N}])(?<modifier>" + Modifiers + @")\s*\+\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SingleKey = new(@"(?<=\+)[a-z](?=$|[,\s])|(?<!\w)f[0-9]{1,2}(?=$|[,\s])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static (string Label, string? Shortcut) Text(string name, string? accelerator)
    {
        string label = name.Trim();
        string? shortcut = string.IsNullOrWhiteSpace(accelerator) ? null : NormalizeShortcut(accelerator);
        var suffix = LabelShortcut.Match(label);
        if (suffix.Success)
        {
            string inline = NormalizeShortcut(suffix.Groups["shortcut"].Value);
            if (shortcut is null || inline.Equals(shortcut, StringComparison.OrdinalIgnoreCase))
                return (suffix.Groups["label"].Value.TrimEnd(), shortcut ?? inline);
        }
        return (label, shortcut);
    }

    internal static string NormalizeShortcut(string shortcut)
    {
        string normalized = ModifierToken.Replace(shortcut.Trim(), match =>
            (match.Groups["modifier"].Value.ToLowerInvariant() switch
            {
                "ctrl" or "control" or "contrôle" or "strg" => "Ctrl",
                "shift" or "maj" or "majuscule" or "umschalt" => "Shift",
                "win" or "windows" => "Win",
                "cmd" or "command" => "Cmd",
                "altgr" => "AltGr",
                "option" => "Option",
                _ => "Alt"
            }) + "+");
        return SingleKey.Replace(normalized, match => match.Value.ToUpperInvariant());
    }

    internal static string Capitalize(string label)
    {
        var elements = StringInfo.GetTextElementEnumerator(label);
        while (elements.MoveNext())
        {
            string first = elements.GetTextElement();
            if (!char.IsLetter(first, 0)) continue;
            if (!char.IsLower(first, 0)) break;
            int index = elements.ElementIndex;
            return label[..index] + first.ToUpper(CultureInfo.CurrentUICulture) + label[(index + first.Length)..];
        }
        return label;
    }

    private static readonly (string Glyph, string[] Terms)[] Icons =
    [
        ("\uE736", ["documentation", "user guide", "guide utilisateur", "manual", "manuel"]),
        ("\uE765", ["keyboard shortcuts", "raccourcis clavier", "key bindings", "keybindings"]),
        ("\uE734", ["what s new", "whats new", "release notes", "nouveautes", "notes de version", "journal des modifications"]),
        ("\uE9D9", ["troubleshooting", "troubleshoot", "depannage", "diagnostics", "diagnostic", "task manager", "gestionnaire des taches"]),
        ("\uE9D2", ["system status", "etat du systeme", "performance trace", "trace de performances", "trace de performance", "performance"]),
        ("\uE939", ["feedback", "avis", "send feedback", "commentaires"]),
        ("\uE777", ["check for updates", "mises a jour", "mise a jour", "software update"]),
        ("\uEA1F", ["about", "a propos", "informations sur"]),
        ("\uE897", ["help", "aide", "support", "assistance"]),
        ("\uE72B", ["back", "go back", "previous", "retour", "precedent", "precedente"]),
        ("\uE72A", ["forward", "go forward", "next", "suivant", "suivante"]),
        ("\uE8A3", ["zoom in", "zoom avant", "agrandir le zoom"]),
        ("\uE71F", ["zoom out", "zoom arriere", "reduire le zoom"]),
        ("\uE9A6", ["actual size", "reset zoom", "default zoom", "taille reelle", "reinitialiser le zoom"]),
        ("\uE740", ["full screen", "fullscreen", "plein ecran", "maximize", "maximiser"]),
        ("\uE756", ["terminal", "command prompt", "invite de commandes", "console"]),
        ("\uE8AB", ["switch between", "basculer entre", "passer de"]),
        ("\uE718", ["pin", "unpin", "epingler", "desepingler"]),
        ("\uE99C", ["sidebar", "side bar", "side panel", "barre laterale", "panneau lateral", "panneau de navigation", "navigation pane"]),
        ("\uE774", ["browser", "navigateur", "open in browser"]),
        ("\uE721", ["search", "find", "rechercher", "recherche", "chercher", "trouver", "quick open"]),
        ("\uE81C", ["history", "historique"]),
        ("\uE8A7", ["new window", "nouvelle fenetre"]),
        ("\uE7FD", ["new tab", "reopen closed tab", "nouvel onglet", "rouvrir l onglet ferme"]),
        ("\uE74E", ["save", "save as", "enregistrer", "sauvegarder"]),
        ("\uE7A7", ["undo", "annuler"]),
        ("\uE7A6", ["redo", "retablir", "retablissement"]),
        ("\uE8C6", ["cut", "couper"]),
        ("\uE8C8", ["copy", "copier", "copie"]),
        ("\uE77F", ["paste", "coller"]),
        ("\uE762", ["select all", "tout selectionner", "selectionner tout"]),
        ("\uE749", ["print", "imprimer", "impression"]),
        ("\uE713", ["settings", "preferences", "parametres", "options"]),
        ("\uE72C", ["refresh", "reload", "actualiser", "recharger"]),
        ("\uE72D", ["share", "partager"]),
        ("\uE74D", ["delete", "supprimer"]),
        ("\uE921", ["minimize", "reduire"]),
        ("\uE923", ["restore", "restaurer"]),
        ("\uE838", ["open", "ouvrir"]),
        ("\uE711", ["close", "fermer", "quit", "quitter"]),
        ("\uE710", ["new", "nouveau", "nouvelle", "create", "creer"])
    ];

    internal static string Icon(string label, bool submenu)
    {
        var words = Words(label);
        string best = submenu ? "\uE9A4" : "\uE712";
        int specificity = 0;
        foreach (var (glyph, terms) in Icons)
            foreach (var term in terms)
                if (term.Length > specificity && words.Contains(" " + term + " ", StringComparison.Ordinal))
                {
                    best = glyph;
                    specificity = term.Length;
                }
        return best;
    }

    private static string Words(string label)
    {
        var words = new StringBuilder(label.Length + 2).Append(' ');
        foreach (char character in label.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(character)) words.Append(char.ToLowerInvariant(character));
            else if (words[^1] != ' ') words.Append(' ');
        }
        if (words[^1] != ' ') words.Append(' ');
        return words.ToString();
    }
}
