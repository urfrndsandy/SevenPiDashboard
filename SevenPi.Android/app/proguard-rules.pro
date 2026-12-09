# kotlinx.serialization: keep generated serializers for the API models.
-keepattributes *Annotation*, InnerClasses
-dontnote kotlinx.serialization.**
-keepclassmembers @kotlinx.serialization.Serializable class com.sevenpi.app.** {
    *** Companion;
    kotlinx.serialization.KSerializer serializer(...);
}
-keep,includedescriptorclasses class com.sevenpi.app.**$$serializer { *; }

# SignalR Java client (Gson + reflection) and its logging facade.
-keep class com.microsoft.signalr.** { *; }
-keep class com.google.gson.** { *; }
-dontwarn org.slf4j.**
-dontwarn com.microsoft.signalr.**
