import com.android.tools.r8.*;
import com.android.tools.r8.diagnostic.*;
import com.android.tools.r8.references.MethodReference;
import com.android.tools.r8.tracereferences.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.util.*;
import java.util.zip.*;
import javax.tools.ToolProvider;

/** Produces raw inference and structured diagnostics. The Node policy admits it. */
class InferInstrumentationKeeps {
  static String encoded(String value) { return Base64.getEncoder().encodeToString(value.getBytes(StandardCharsets.UTF_8)); }
  static String method(MethodReference value) { return value.getHolderClass().getDescriptor() + "->" + value.getMethodName() + value.getMethodDescriptor(); }
  static boolean classEntry(String name) { return name.endsWith(".class") && !name.startsWith("META-INF/") && !name.startsWith("/") && !name.contains("../") && !name.contains("\\"); }
  static void add(Map<String, byte[]> classes, String name, byte[] bytes) {
    if (!classEntry(name)) throw new IllegalStateException("Unsafe original class path");
    byte[] previous = classes.putIfAbsent(name, bytes);
    if (previous != null && !Arrays.equals(previous, bytes)) throw new IllegalStateException("Conflicting original class: " + name);
  }
  static void load(Map<String, byte[]> classes, Path path) throws IOException {
    if (Files.isSymbolicLink(path)) throw new IllegalStateException("Symbolic input is not supported");
    if (Files.isDirectory(path)) {
      try (var files = Files.walk(path)) {
        for (Path file : files.filter(Files::isRegularFile).filter(p -> p.toString().endsWith(".class")).toList()) {
          if (Files.isSymbolicLink(file)) throw new IllegalStateException("Symbolic class input");
          add(classes, path.relativize(file).toString().replace(File.separatorChar, '/'), Files.readAllBytes(file));
        }
      }
    } else try (ZipFile zip = new ZipFile(path.toFile())) {
      Set<String> names = new HashSet<>();
      for (ZipEntry entry : Collections.list(zip.entries())) {
        if (!names.add(entry.getName())) throw new IllegalStateException("Duplicate original archive entry");
        if (classEntry(entry.getName())) try (InputStream in = zip.getInputStream(entry)) { add(classes, entry.getName(), in.readAllBytes()); }
      }
    }
  }
  static void save(Map<String, byte[]> classes, Path file) throws IOException {
    try (ZipOutputStream out = new ZipOutputStream(Files.newOutputStream(file, StandardOpenOption.CREATE_NEW))) {
      for (var entry : classes.entrySet()) { ZipEntry item = new ZipEntry(entry.getKey()); item.setTime(0); out.putNextEntry(item); out.write(entry.getValue()); out.closeEntry(); }
    }
  }
  static class Diagnostics implements DiagnosticsHandler {
    int missing = 0;
    final boolean emit;
    final List<String> records = new ArrayList<>();
    Diagnostics(boolean emit) { this.emit = emit; }
    public DiagnosticsLevel modifyDiagnosticsLevel(DiagnosticsLevel level, Diagnostic value) {
      // Preserve every missing definition as structured data, finish inference,
      // then let the parent reject anything outside its exact reviewed boundary.
      return value instanceof MissingDefinitionsDiagnostic ? DiagnosticsLevel.WARNING : level;
    }
    void report(String level, Diagnostic value) {
      if (value instanceof MissingDefinitionsDiagnostic diagnostic) {
        for (MissingDefinitionInfo item : diagnostic.getMissingDefinitions()) {
          List<String> contexts = new ArrayList<>();
          for (DefinitionContext context : item.getReferencedFromContexts()) contexts.add(context.isMethodContext() ? method(context.asMethodContext().getMethodReference()) : "non-method-context");
          Collections.sort(contexts);
          String record = "MISSING\t" + (item.isMissingMethod() ? "method" : "other") + "\t" + encoded(item.isMissingMethod() ? method(item.asMissingMethod().getMethodReference()) : item.getDiagnosticMessage()) + "\t" + encoded(String.join("\n", contexts));
          records.add(record); if (emit) System.out.println(record);
          missing++;
        }
      } else { String record = "DIAGNOSTIC\t" + level + "\t" + encoded(value.getDiagnosticMessage()); records.add(record); if (emit) System.out.println(record); }
    }
    public void error(Diagnostic value) { report("error", value); }
    public void warning(Diagnostic value) { report("warning", value); }
    public void info(Diagnostic value) { report("info", value); }
  }
  static void infer(Diagnostics diagnostics, Path target, Path source, List<Path> libraries, Path jdk, Path rules) throws Exception {
    TraceReferences.run(TraceReferencesCommand.builder(diagnostics).addLibraryFiles(libraries)
      .addLibraryResourceProvider(JdkClassFileProvider.fromJdkHome(jdk)).addTargetFiles(target).addSourceFiles(source)
      .setConsumer(new TraceReferencesCheckConsumer(TraceReferencesKeepRules.builder().setAllowObfuscation(false).setOutputPath(rules).build())).build());
  }
  static void controls(Path output, Path jdk) throws Exception {
    Path fixture = Files.createDirectory(output.resolve("controls")), classes = Files.createDirectory(fixture.resolve("classes"));
    Path targetFile = fixture.resolve("Target.java"), sourceFile = fixture.resolve("Source.java");
    Files.writeString(targetFile, "package inferenceprobe; public class Target { public static void probe() {} }");
    Files.writeString(sourceFile, "package inferenceprobe; public class Source { public static void run() { Target.probe(); } }");
    var compiler = ToolProvider.getSystemJavaCompiler(); if (compiler == null) throw new IllegalStateException("A full managed JDK is required");
    if (compiler.run(null, null, null, "-proc:none", "-d", classes.toString(), targetFile.toString(), sourceFile.toString()) != 0) throw new IllegalStateException("Positive inference fixture did not compile");
    Map<String, byte[]> target = new TreeMap<>(), source = new TreeMap<>();
    target.put("inferenceprobe/Target.class", Files.readAllBytes(classes.resolve("inferenceprobe/Target.class")));
    source.put("inferenceprobe/Source.class", Files.readAllBytes(classes.resolve("inferenceprobe/Source.class")));
    Path valid = fixture.resolve("valid.jar"), callers = fixture.resolve("source.jar"), broken = fixture.resolve("broken.jar"); save(target, valid); save(source, callers);
    Diagnostics positive = new Diagnostics(false); Path positiveRules = fixture.resolve("positive.pro"); infer(positive, valid, callers, List.of(), jdk, positiveRules);
    if (!positive.records.isEmpty() || !Files.readString(positiveRules).contains("public static void probe();")) throw new IllegalStateException("Positive inference control failed");
    Files.writeString(targetFile, "package inferenceprobe; public class Target {}");
    if (compiler.run(null, null, null, "-proc:none", "-d", classes.toString(), targetFile.toString()) != 0) throw new IllegalStateException("Negative inference fixture did not compile");
    target.put("inferenceprobe/Target.class", Files.readAllBytes(classes.resolve("inferenceprobe/Target.class"))); save(target, broken);
    Diagnostics negative = new Diagnostics(false); infer(negative, broken, callers, List.of(), jdk, fixture.resolve("negative.pro"));
    String missing = "Linferenceprobe/Target;->probe()V", caller = "Linferenceprobe/Source;->run()V";
    if (!negative.records.equals(List.of("MISSING\tmethod\t" + encoded(missing) + "\t" + encoded(caller)))) throw new IllegalStateException("Missing-definition checking control failed");
    System.out.println("CONTROL\tpositive\t0"); System.out.println("CONTROL\tnegative\t" + encoded(missing) + "\t" + encoded(caller));
  }
  public static void main(String[] args) throws Exception {
    if (args.length != 3) throw new IllegalArgumentException("Expected input manifest, fresh output directory and host JDK home");
    Path output = Path.of(args[1]);
    Map<String, byte[]> target = new TreeMap<>(), source = new TreeMap<>(); List<Path> libraries = new ArrayList<>();
    for (String line : Files.readAllLines(Path.of(args[0]), StandardCharsets.UTF_8)) {
      String[] row = line.split("\t", -1); if (row.length != 2) throw new IllegalStateException("Incomplete inference manifest");
      Path file = Path.of(new String(Base64.getDecoder().decode(row[1]), StandardCharsets.UTF_8));
      switch (row[0]) { case "target" -> load(target, file); case "source" -> load(source, file); case "library" -> libraries.add(file); default -> throw new IllegalStateException("Unknown inference input role"); }
    }
    int overlap = 0;
    for (String name : new ArrayList<>(source.keySet())) if (target.containsKey(name)) {
      if (!Arrays.equals(source.get(name), target.get(name))) throw new IllegalStateException("Different shared runtime class: " + name);
      source.remove(name); overlap++;
    }
    if (target.isEmpty() || source.isEmpty() || libraries.isEmpty()) throw new IllegalStateException("Incomplete inference class sets");
    Path targetJar = output.resolve("target.jar"), sourceJar = output.resolve("source.jar");
    save(target, targetJar); save(source, sourceJar);
    Files.write(output.resolve("target-classes.txt"), target.keySet(), StandardCharsets.UTF_8, StandardOpenOption.CREATE_NEW);
    Files.write(output.resolve("source-classes.txt"), source.keySet(), StandardCharsets.UTF_8, StandardOpenOption.CREATE_NEW);
    controls(output, Path.of(args[2]));
    System.out.println("MODE\tpreserve-referenced-names");
    System.out.println("NATIVE\t" + encoded(Version.getMajorVersion() + "." + Version.getMinorVersion() + "." + Version.getPatchVersion()));
    System.out.println("CLASSES\t" + target.size() + "\t" + source.size() + "\t" + overlap);
    Diagnostics diagnostics = new Diagnostics(true);
    infer(diagnostics, targetJar, sourceJar, libraries, Path.of(args[2]), output.resolve("raw.pro"));
    System.out.println("OK\t" + diagnostics.missing);
  }
}
