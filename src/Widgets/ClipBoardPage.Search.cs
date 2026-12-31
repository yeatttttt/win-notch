using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace WinNotch.Widgets;

internal sealed partial class ClipBoardPage
{
    Button? searchToggle,searchReset;
    DockPanel? searchLane;
    TextBox? searchInput;
    string searchQuery="";
    bool searchOpen,searchInvalid,searchSync,searchRetired;
    long searchMenuEpoch,searchRowEpoch;
    internal bool SearchOpen=>searchOpen;
    internal bool SearchBlocksBulkClear=>parallel&&(searchQuery.Length!=0||searchInvalid);
    internal string SearchQuery=>searchQuery;
    internal TextBox? SearchInput=>searchInput;
    // Detached route tests inject a writer, but exercise the same actual
    // ClipboardHistoryPublication.Copy and private OLE payload as production.
    internal Action<DataObject>? ClipboardPublisherFixture{get;set;}
    internal Task LastCopyCompletion{get;private set;}=Task.CompletedTask;

    bool SearchRouteCurrent=>!TemplateOpen&&DetachedClipboardRouteCurrent;
    bool DetachedClipboardRouteCurrent=>!detached&&!searchRetired&&
        (Window.GetWindow(this) is not Capsule owner||owner.Expanded&&!owner.PageOpen&&!owner.ClipboardSessionLocked&&owner.CurrentWidget is TransferPage page&&ReferenceEquals(page.Clipboard,this));
    bool CurrentSearchMenu(long epoch)=>!parallel||epoch==searchMenuEpoch&&SearchRouteCurrent;
    bool CurrentSearchRow(Snippet clip,long epoch,long captureRevision)=>!parallel||
        SearchRouteCurrent&&epoch==searchRowEpoch&&clip.CaptureRevision==captureRevision&&clips.Any(c=>ReferenceEquals(c,clip));

    void AddSearchAction(DockPanel header)
    {
        searchToggle=new Button{Content="\uE721",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=13,
            Width=24,Height=24,Padding=new(0),Tag="clip-search-open",Cursor=Cursors.Hand};
        searchToggle.SetResourceReference(StyleProperty,"LinearNav");SetDock(searchToggle,Dock.Right);header.Children.Add(searchToggle);
        searchToggle.Click+=(_,_)=>{if(searchOpen)CloseSearch();else OpenSearch();};
        RefreshSearchChrome();
    }
    void BuildSearchLane()
    {
        searchLane=new DockPanel{Margin=new(0,3,0,4),Visibility=Visibility.Collapsed,LastChildFill=true};
        searchInput=new TextBox{Tag="clip-search-input",Height=29,MaxLength=ClipboardTextSearch.MaxQuery,IsUndoEnabled=false,
            Padding=new(6,3,6,3),FontSize=12,VerticalContentAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.NoWrap};
        var label=Ui.Pick("Поиск по тексту в группе","Search text in current group");
        InputField.SetPlaceholder(searchInput,label);AutomationProperties.SetName(searchInput,label);
        searchReset=new Button{Content="×",Tag="clip-search-reset",Width=25,Height=29,Padding=new(0),Margin=new(4,0,0,0),Cursor=Cursors.Hand};
        searchReset.ToolTip=Ui.Pick("Очистить поиск","Clear search");AutomationProperties.SetName(searchReset,(string)searchReset.ToolTip);
        searchReset.SetResourceReference(StyleProperty,"LinearNav");SetDock(searchReset,Dock.Right);searchLane.Children.Add(searchReset);searchLane.Children.Add(searchInput);
        SetDock(searchLane,Dock.Top);Children.Add(searchLane);
        searchInput.TextChanged+=(_,_)=>SearchTextChanged();
        searchInput.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&TryCloseSearch())e.Handled=true;};
        searchReset.Click+=(_,_)=>ResetSearchQuery();
        RefreshSearchChrome();
    }
    void OpenSearch()
    {
        if(!parallel||searchOpen||ClearDialogOpen||!SearchRouteCurrent||searchInput==null)return;
        CancelGroupEdit();searchOpen=true;InvalidateSearchMenus();RefreshSearchChrome();Render();
        if(Window.GetWindow(this) is Capsule owner)owner.RequestKeyboardInput(this,searchInput);
        else if(IsVisible)searchInput.Focus();
    }
    void WriteSearchInput(string value)
    {if(searchInput==null)return;searchSync=true;try{searchInput.Text=value;}finally{searchSync=false;}}
    void SearchTextChanged()
    {
        if(searchSync||searchInput==null)return;
        if(!searchOpen||!SearchRouteCurrent||ClearDialogOpen){WriteSearchInput(searchQuery);return;}
        bool wasBlocked=SearchBlocksBulkClear;
        if(searchInput.Text.Length>ClipboardTextSearch.MaxQuery){searchInvalid=true;WriteSearchInput(searchQuery);}
        else{searchQuery=searchInput.Text;searchInvalid=false;}
        // Bulk-clear authorization changes only across the empty/active
        // boundary. Retire every old menu ticket; only eagerly rebuild tabs
        // at that boundary, lazily renew another explicit menu opening.
        InvalidateSearchMenus(rebuild:wasBlocked!=SearchBlocksBulkClear);
        RefreshSearchChrome();Render();
    }
    void ResetSearchQuery()
    {
        if(!searchOpen||!SearchRouteCurrent||ClearDialogOpen)return;
        bool blocked=SearchBlocksBulkClear;searchQuery="";searchInvalid=false;WriteSearchInput("");
        if(blocked)InvalidateSearchMenus();
        RefreshSearchChrome();Render();
        if(Window.GetWindow(this) is Capsule owner)owner.RequestKeyboardInput(this,searchInput);else if(IsVisible)searchInput?.Focus();
    }
    void RefreshSearchChrome()
    {
        if(searchToggle!=null)
        {
            searchToggle.ToolTip=searchOpen?Ui.Pick("Закрыть поиск","Close search"):Ui.Pick("Поиск по тексту","Search text");
            AutomationProperties.SetName(searchToggle,(string)searchToggle.ToolTip);
            searchToggle.Foreground=searchOpen?Parallel.Ink:Parallel.Muted;
        }
        if(searchLane!=null){searchLane.Visibility=searchOpen?Visibility.Visible:Visibility.Collapsed;searchLane.IsEnabled=!ClearDialogOpen;}
        if(searchReset!=null)searchReset.IsEnabled=SearchBlocksBulkClear;
    }
    internal bool TryCloseSearch()
    {
        if(TryCloseTemplates())return true;
        if(!searchOpen)return false;CloseSearch();return true;
    }
    void CloseSearch(bool release=true,bool render=true)
    {
        if(!searchOpen&&!SearchBlocksBulkClear)return;
        searchOpen=false;searchQuery="";searchInvalid=false;WriteSearchInput("");
        InvalidateSearchMenus();RefreshSearchChrome();
        if(release&&inlineEditor==null&&!ClearDialogOpen&&openGroupMenus==0&&Window.GetWindow(this) is Capsule owner)
            owner.ReleaseKeyboardInput(this,restorePrevious:true);
        if(render)Render();
    }
    // Never carry query text across loss of keyboard foreground, route/pane
    // retirement, collapse or workspace replacement.
    internal void ResetSearchOnDeactivation()
    {
        if(!parallel||searchRetired)return;
        CloseTemplates(release:false);
        if(searchOpen||SearchBlocksBulkClear)CloseSearch(release:false);
        else InvalidateSearchMenus();
    }
    internal void RetireSearchSurface()
    {
        if(!parallel||searchRetired)return;
        CloseTemplates(release:false,render:false);
        searchRetired=true;
        bool wasOpen=searchOpen||SearchBlocksBulkClear;
        CloseSearch(render:false);if(!wasOpen)InvalidateSearchMenus();
        searchRowEpoch++;
        foreach(var row in rows.Children.OfType<FrameworkElement>())CloseDetachedRowMenus(row);
        rows.Children.Clear();status.Text="";RefreshClear();
    }
    internal void EnterSearchSurface()
    {
        if(!parallel||!searchRetired||detached)return;
        if(Window.GetWindow(this) is Capsule owner&&(!owner.Expanded||owner.PageOpen||owner.ClipboardSessionLocked))return;
        searchRetired=false;InvalidateSearchMenus();Render();
    }
    void InvalidateSearchMenus(bool rebuild=true)
    {
        searchMenuEpoch++;
        foreach(var (id,tab) in groupTabs)
        {
            if(tab.ContextMenu is {} old){if(old.IsOpen)old.IsOpen=false;old.PlacementTarget=null;}
            if(rebuild)tab.ContextMenu=GroupMenu(id,tab);
        }
        if(groupOverflow?.ContextMenu is {} overflow){if(overflow.IsOpen)overflow.IsOpen=false;overflow.PlacementTarget=null;groupOverflow.ContextMenu=null;}
    }
    ClipboardSearchProjection? CurrentProjection()=>!SearchBlocksBulkClear?null:searchInvalid?
        ClipboardTextSearch.Empty(ClipboardSearchStatus.InvalidQuery):ClipboardTextSearch.Project(clips,group,searchQuery);
    string SearchStatus(ClipboardSearchProjection projection)=>projection.Status switch
    {
        ClipboardSearchStatus.InvalidQuery=>Ui.Pick("До 256 символов. Очистите поиск.","Up to 256 characters. Clear search."),
        ClipboardSearchStatus.SourceUnavailable=>Ui.Pick("История недоступна для поиска.","History unavailable for search."),
        ClipboardSearchStatus.NoMatches=>Ui.Pick($"Совпадений: 0 из {projection.GroupCount}",$"Matches: 0 of {projection.GroupCount}"),
        _=>Ui.Pick($"Совпадений: {projection.Rows.Count} из {projection.GroupCount}",$"Matches: {projection.Rows.Count} of {projection.GroupCount}")
    };
}