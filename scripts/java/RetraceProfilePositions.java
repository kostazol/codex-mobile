import com.android.tools.r8.*;
import com.android.tools.r8.references.*;
import com.android.tools.r8.retrace.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.util.*;
import java.util.regex.*;

class RetraceProfilePositions {
  public static void main(String[] args) throws Exception {
    if (args.length != 3) throw new IllegalArgumentException("Expected queries, matching mapping, origins output");
    DiagnosticsHandler diagnostics = new DiagnosticsHandler() {
      @Override public void error(Diagnostic diagnostic) { throw new IllegalStateException(diagnostic.getDiagnosticMessage()); }
      @Override public void warning(Diagnostic diagnostic) { throw new IllegalStateException(diagnostic.getDiagnosticMessage()); }
    };
    Retracer retracer = Retracer.createDefault(ProguardMapProducer.fromPath(Path.of(args[1])), diagnostics);
    Pattern method = Pattern.compile("^[HSP]*(L[^;]+;)->([^()]+)(\\(.*\\).+)$");
    Set<String> origins = new TreeSet<>(); int queries = 0;
    for (String line : Files.readAllLines(Path.of(args[0]), StandardCharsets.UTF_8)) {
      String[] fields = line.split("\t", -1); if (fields.length != 3) throw new IllegalStateException("Invalid query");
      Matcher rule = method.matcher(fields[1]); if (!rule.matches()) throw new IllegalStateException("Invalid covered residual method");
      int position = Integer.parseInt(fields[2]); queries++;
      MethodReference reference = Reference.methodFromDescriptor(rule.group(1), rule.group(2), rule.group(3));
      RetraceFrameResult result = retracer.retraceFrame(RetraceStackTraceContext.empty(), OptionalInt.of(position), reference);
      result.stream().filter(element -> !element.isUnknown()).forEach(element -> element.stream().forEach(frame -> {
        RetracedMethodReference value = frame.getMethodReference(); if (!value.isKnown()) return;
        MethodReference original = value.asKnown().getMethodReference();
        String holder = original.getHolderClass().getDescriptor();
        if (holder.startsWith("Ldev/codex/mobile/")) origins.add(fields[0] + "\t" + holder + "->" + original.getMethodName() + original.getMethodDescriptor() + "\t" + fields[1] + "\t" + position);
      }));
    }
    Files.write(Path.of(args[2]), origins, StandardCharsets.UTF_8);
    System.out.println("QUERIES\t" + queries + "\nAPP_ORIGINS\t" + origins.size());
  }
}
