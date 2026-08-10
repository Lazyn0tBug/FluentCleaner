namespace FluentCleaner.Operations.FileSystem;

// Vista+ KNOWNFOLDERID GUIDs for the folders PathExpander maps. The
// numeric values are fixed by Windows and do not change between
// versions (so caching them as static readonly is safe across
// process lifetimes).
//
// These cover every Environment.SpecialFolder value that BCL's
// Environment.GetFolderPath supports, plus LocalLowAppData (which
// has no Environment.SpecialFolder equivalent -- the BCL
// workaround is Path.Combine(LocalAppData, "..", "LocalLow") which
// is fragile on junctioned %LocalAppData%).
//
// Reference: https://learn.microsoft.com/en-us/windows/win32/shell/knownfolderid
public static class KnownFolder
{
    public static readonly Guid RoamingAppData     = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
    public static readonly Guid LocalAppData       = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    public static readonly Guid LocalLowAppData    = new("A520A1A4-1780-4FF6-BD18-167343C5AF01");
    public static readonly Guid ProgramFiles       = new("905E63B6-C1BF-494E-B29C-65B732D337D1");
    public static readonly Guid ProgramFilesX86    = new("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E");
    public static readonly Guid ProgramData        = new("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97");
    public static readonly Guid UserProfile        = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");
    public static readonly Guid Documents          = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
    public static readonly Guid Desktop            = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    public static readonly Guid Music              = new("A0C69A99-21C8-4671-8703-7934162FCF1D");
    public static readonly Guid Pictures           = new("0DDD015D-B06C-45D5-8C4C-F59713854639");
    public static readonly Guid Videos             = new("35286A68-3C57-41A1-BBB1-0EAE73D76C95");
    public static readonly Guid Windows            = new("F38BF404-1D43-42F2-9305-67DE0B28FC23");
    public static readonly Guid System             = new("1AC14E77-02E7-4E5D-B744-2EB1AE5198B7");
    public static readonly Guid SystemX86          = new("D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27");
}
