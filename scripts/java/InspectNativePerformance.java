import com.android.tools.profgen.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.*;
import java.util.zip.*;

class InspectNativePerformance {
  static String encode(String value) { return Base64.getEncoder().encodeToString(value.getBytes(StandardCharsets.UTF_8)); }
  public static void main(String[] args) throws Exception {
    if (args.length < 2 || args.length > 3) throw new IllegalArgumentException("Expected APK, decoded rules and optional mapping");
    File file = new File(args[0]);
    ArtProfile binary;
    int dexEntries = 0;
    try (ZipFile zip = new ZipFile(file)) {
      ZipEntry profile = zip.getEntry("assets/dexopt/baseline.prof");
      if (profile == null) throw new IllegalStateException("Packaged profile missing");
      try (InputStream input = zip.getInputStream(profile)) { binary = ArtProfileKt.ArtProfile(input); }
      if (binary == null || binary.getProfileData().isEmpty()) throw new IllegalStateException("Packaged profile did not decode");
      Set<String> names = new HashSet<>();
      for (Enumeration<? extends ZipEntry> entries = zip.entries(); entries.hasMoreElements();) {
        ZipEntry entry = entries.nextElement();
        String name = entry.getName();
        if (!names.add(name)) throw new IllegalStateException("Duplicate APK entry");
        if (entry.isDirectory() || !(name.matches("classes(?:[2-9]|[1-9][0-9]+)?\\.dex") || name.equals("resources.arsc") || name.startsWith("res/") || name.startsWith("assets/"))) continue;
        if (name.endsWith(".dex")) dexEntries++;
        MessageDigest digest = MessageDigest.getInstance("SHA-256"); long length = 0;
        try (InputStream input = zip.getInputStream(entry)) {
          byte[] buffer = new byte[65536]; int bytes;
          while ((bytes = input.read(buffer)) >= 0) { digest.update(buffer, 0, bytes); length += bytes; }
        }
        if (length != entry.getSize()) throw new IllegalStateException("APK entry length mismatch");
        System.out.println("ENTRY\t" + encode(name) + "\t" + HexFormat.of().formatHex(digest.digest()) + "\t" + length);
      }
    }
    if (dexEntries == 0) throw new IllegalStateException("APK has no compiled DEX");
    Apk apk = DexDataKt.Apk(file, file.getName());
    Set<String> markers = new TreeSet<>();
    for (DexFile dex : apk.getDexes()) for (String value : dex.getStringPool$profgen()) if (value.startsWith("~~D8{") || value.startsWith("~~R8{")) markers.add(value);
    if (markers.isEmpty()) throw new IllegalStateException("Packaged compiler marker absent");
    for (String marker : markers) System.out.println("MARKER\t" + encode(marker));
    Map<DexFile, DexFileData> rebound = new LinkedHashMap<>();
    for (Map.Entry<DexFile, DexFileData> entry : binary.getProfileData().entrySet()) {
      DexFile original = entry.getKey(); String name = original.getName();
      int separator = Math.max(name.lastIndexOf('!'), name.lastIndexOf(':'));
      if (separator >= 0) name = name.substring(separator + 1);
      if (name.endsWith(".apk")) name = "classes.dex";
      DexFile match = null;
      for (DexFile dex : apk.getDexes()) if (dex.getName().equals(name) && dex.getDexChecksum() == original.getDexChecksum()) {
        if (match != null) throw new IllegalStateException("Ambiguous packaged DEX"); match = dex;
      }
      if (match == null || rebound.containsKey(match)) throw new IllegalStateException("Profile does not match unique packaged DEX");
      rebound.put(match, entry.getValue());
      System.out.println("PROFILE_DEX\t" + encode(name) + "\t" + Long.toUnsignedString(match.getDexChecksum()));
    }
    ObfuscationMap mapping = args.length == 3 ? ObfuscationMapKt.ObfuscationMap(new File(args[2])) : new ObfuscationMap(Collections.emptyList());
    try (PrintStream output = new PrintStream(new FileOutputStream(args[1]), false, StandardCharsets.UTF_8)) { new ArtProfile(rebound, file.getName()).print(output, mapping); }
    System.out.println("OK\t" + rebound.size() + "\t" + dexEntries);
  }
}
