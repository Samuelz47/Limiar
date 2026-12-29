# Regras do R8 do app. O plugin do Flutter lê este arquivo sozinho no build de release.
#
# No AGP 9, `-keep class X` não guarda mais o construtor sem parâmetros. As regras que o Room 2.2.5 e o
# WorkManager 2.7.0 (trazidos pelo AdMob) publicam contam com ele, e os dois criam estas classes por
# reflexão. Sem o do banco, o app fecha na abertura, antes do Flutter. O CI confere no seeds.txt.
-keep class * extends androidx.room.RoomDatabase { <init>(); }
-keep class * extends androidx.work.InputMerger { <init>(); }
