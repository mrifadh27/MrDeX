# kotlinx.serialization ships consumer rules; these keep the generated serializers for our wire types.
-keepattributes *Annotation*, InnerClasses
-keepclassmembers class com.mrdex.companion.protocol.** {
    *** Companion;
}
-keepclasseswithmembers class com.mrdex.companion.protocol.** {
    kotlinx.serialization.KSerializer serializer(...);
}
-keepclassmembers class com.mrdex.companion.security.TrustedComputer { *** Companion; }
-keepclasseswithmembers class com.mrdex.companion.security.TrustedComputer {
    kotlinx.serialization.KSerializer serializer(...);
}
-keepclassmembers class com.mrdex.companion.files.FileRoot { *** Companion; }
-keepclasseswithmembers class com.mrdex.companion.files.FileRoot {
    kotlinx.serialization.KSerializer serializer(...);
}
