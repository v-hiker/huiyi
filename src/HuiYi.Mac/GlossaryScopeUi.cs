using Avalonia.Controls;
using HuiYi.Localization;

namespace HuiYi.Mac;

internal static class GlossaryScopeUi
{
    internal sealed record ScopeChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    internal static string? Project(ComboBox box) =>
        box.SelectedItem is ScopeChoice { Id.Length: > 0 } choice ? choice.Id : null;

    internal static void Fill(ComboBox box, SessionStore store, string? project, bool allProjects = true)
    {
        var items = new[] { new ScopeChoice("", L.T("全局词库")) }
            .Concat(store.Groups.Where(g => allProjects || g.Id == project).Select(g => new ScopeChoice(g.Id, L.F("项目：{0}", g.Name))))
            .ToList();
        box.ItemsSource = items;
        box.SelectedItem = items.FirstOrDefault(c => c.Id == (project ?? "")) ?? (project == null ? items[0] : null);
    }

    internal static string ScopeName(SessionStore store, string? project) => project == null ? L.T("全局词库")
        : store.Groups.FirstOrDefault(g => g.Id == project) is { } group ? L.F("项目：{0}", group.Name) : L.T("项目已不存在");

    internal static string Error(GlossaryWriteResult result) => L.T(result switch
    {
        GlossaryWriteResult.Empty => "请输入正确写法。",
        GlossaryWriteResult.Conflict => "已有同名词条，或词条已变更。请重新选择或改名。",
        GlossaryWriteResult.InvalidProject => "项目已不存在，请另选保存范围。",
        GlossaryWriteResult.ConfirmationRequired => "请先确认合并。",
        GlossaryWriteResult.ProjectDisabled => "项目词条已停用。启用后才能提升为全局。",
        GlossaryWriteResult.GlobalDisabled => "同名全局词条已停用，项目词条已保留。",
        GlossaryWriteResult.GlobalTemplateLimited => "同名全局词条限定了纪要模板，项目词条已保留。",
        GlossaryWriteResult.GlobalSpellingConflict => "写法已被其他全局词条使用。修改后再提升。",
        GlossaryWriteResult.SourceRemovalFailed => "已写入目标词库，原词条未能移除。请重试。",
        _ => "保存失败，请检查数据目录的写入权限后重试。",
    });

    internal static string Describe(GlossaryTerm term) => $"{term.Text}\n"
        + L.F("常被听成 {0}", term.Misheard is { Count: > 0 } ? string.Join("、", term.Misheard) : "—")
        + "\n" + L.F("译法：{0}", term.Translations.Count > 0 ? GlossaryTerm.FormatTranslations(term.Translations) : "—")
        + (term.Note.Length > 0 ? $"\n{term.Note}" : "");
}
