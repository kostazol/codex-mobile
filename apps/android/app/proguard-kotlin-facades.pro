# TraceReferences retains the API called by the separate test APK. R8 can
# otherwise repackage the intermediate classes between those retained Kotlin
# facades and their package-private parents, which fails ART access checks.
-keep,allowshrinking,allowoptimization class kotlin.collections.CollectionsKt__MutableCollectionsJVMKt
-keep,allowshrinking,allowoptimization class kotlin.text.StringsKt__RegexExtensionsJVMKt
-keep,allowshrinking,allowoptimization class kotlin.text.StringsKt__StringNumberConversionsJVMKt
