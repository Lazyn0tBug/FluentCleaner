// Round 5.5: expose internals to the WPF test project so the DI-graph
// smoke test can call App.BuildServices() directly. Without this, the
// test would have to mirror every registration in App.xaml.cs — which
// would catch real regressions only by accident.
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("FluentCleaner.Wpf.Tests")]