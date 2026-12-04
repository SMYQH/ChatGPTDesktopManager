# Modular monolith and MVVM notes

**Checked:** 2026-12-05 using Context7 and downloaded Microsoft Learn pages.\
**Use:** Offline planning reference. Refresh Context7 before API, package-version, or platform-compatibility decisions.

## Recommendation for this product

Build one Windows application as a modular monolith. Keep one process and one release unit. Group code by feature and responsibility, with clear boundaries between UI, application workflows, core rules, and Windows integrations.

This manager has no confirmed need to deploy or scale installation, themes, and policy control independently. Microservices would add deployment and communication work, extra processes, and resource use without a stated product benefit. Microsoft architecture guidance describes those costs and recommends weighing them against a real need for independent delivery or scaling.

Use MVVM in the WinUI presentation layer. XAML Views display state. ViewModels expose screen state and commands. Application use cases own workflows. Windows adapters perform operating-system actions. Keep file, process, network, MSIX, and policy operations out of Views and ViewModels.

## Practical starting shape

- **App:** WinUI Views, ViewModels, navigation, and application startup.
- **Application:** feature use cases, workflow state, and narrow adapter contracts.
- **Core:** product models, validation rules, and state transitions that do not need Windows APIs.
- **Windows:** implementations for MSIX operations, elevation, scheduled tasks, files, process/CDP, and policy.
- **Verification projects:** organize checks around core rules, use-case behavior, and Windows integration.

Keep these as a few projects. Start feature areas as folders/namespaces such as Install, Updates, Appearance, Policy, and Diagnostics. Split into more projects only when dependency isolation or stable ownership makes the boundary valuable. Do not add a plugin framework or microservices in the first version.

CommunityToolkit.Mvvm is a candidate helper, not a required architectural boundary. Its documentation describes ObservableObject for property change notifications, RelayCommand for synchronous commands, and AsyncRelayCommand for asynchronous commands with observable running and cancellation state. Confirm current package version and WinUI integration in the implementation plan.

## Sources

- [Microsoft: Common web application architectures](https://learn.microsoft.com/en-us/dotnet/architecture/modern-web-apps-azure/common-web-application-architectures)
- [Microsoft: ObservableObject](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/observableobject)
- [Microsoft: RelayCommand](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/relaycommand)
- [Microsoft: AsyncRelayCommand](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/asyncrelaycommand)

Local HTML copies are next to this note. See [source-index.md](source-index.md).
