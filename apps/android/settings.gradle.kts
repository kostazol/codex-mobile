pluginManagement { repositories { google(); mavenCentral(); gradlePluginPortal() } }
dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories { google(); mavenCentral() }
}
// Security export inspects these actual repositories without disclosing their
// credentials or preventing ordinary builds that use a different source.
val runtimeSecurityRepositories = dependencyResolutionManagement.repositories
gradle.rootProject {
    extensions.extraProperties.set("codexMobileRuntimeSecurityRepositories", runtimeSecurityRepositories)
}
rootProject.name = "CodexMobile"
include(":app")
include(":performance")
