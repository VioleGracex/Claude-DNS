# Kotlinx Serialization
-keepattributes *Annotation*, InnerClasses
-dontnote kotlinx.serialization.AnnotationsKt
-keepclassmembers class kotlinx.serialization.json.** { *** Companion; }
-keepclasseswithmembers class kotlinx.serialization.json.** { kotlinx.serialization.KSerializer serializer(...); }
-keep,includedescriptorclasses class com.aidns.android.**$$serializer { *; }
-keepclassmembers class com.aidns.android.** { *** Companion; }
-keepclasseswithmembers class com.aidns.android.** { kotlinx.serialization.KSerializer serializer(...); }
