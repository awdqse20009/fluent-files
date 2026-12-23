namespace FluentFiles.App.Views;

/// <summary>Обратные вызовы вкладки к странице вкладок (MainPage), которой принадлежит вкладка.</summary>
public interface ITabPageHost
{
    void NewTab();

    void CloseTab(TabPage page);

    void DuplicateTab(TabPage page);

    void RestartElevated(string? path);
}
