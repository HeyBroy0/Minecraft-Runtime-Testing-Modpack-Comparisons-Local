package dev.mcbench.ticks;

import com.google.gson.Gson;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.sun.net.httpserver.Headers;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import net.minecraft.server.MinecraftServer;

import java.io.IOException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.nio.file.AtomicMoveNotSupportedException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.security.MessageDigest;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicLong;

final class GameTickHttpServer {
    private static final Gson GSON = new Gson();
    private static final String CONFIG_RELATIVE_PATH = "config/mcbench-control/game-ticks.json";
    private static final AtomicLong COMPLETED_SERVER_TICKS = new AtomicLong();

    private static volatile HttpServer server;
    private static volatile ExecutorService executor;
    private static volatile String token = "";
    private static volatile String sessionId = "";
    private static volatile Path stateFile;
    private static volatile MinecraftServer activeServer;

    private GameTickHttpServer() {
    }

    static synchronized void start(Path gameDirectory) throws IOException {
        if (server != null) {
            return;
        }

        Path configPath = gameDirectory.resolve(CONFIG_RELATIVE_PATH);
        if (!Files.isRegularFile(configPath)) {
            // The companion is inert in normal Minecraft launches without a matching MCBench run.
            return;
        }

        JsonObject config = JsonParser.parseString(
                Files.readString(configPath, StandardCharsets.UTF_8)).getAsJsonObject();
        String configuredSession = requiredString(config, "sessionId");
        String configuredToken = requiredString(config, "token");
        Path configuredState = Path.of(requiredString(config, "stateFile")).toAbsolutePath().normalize();
        if (!configuredSession.matches("[A-Za-z0-9._-]{8,100}") || configuredToken.length() < 48) {
            throw new IOException("The MCBench game-tick configuration is malformed.");
        }

        HttpServer created = HttpServer.create(
                new InetSocketAddress(InetAddress.getByName("127.0.0.1"), 0), 0);
        ExecutorService pool = Executors.newFixedThreadPool(2, runnable -> {
            Thread thread = new Thread(runnable, "MCBench-GameTick-HTTP");
            thread.setDaemon(true);
            return thread;
        });

        sessionId = configuredSession;
        token = configuredToken;
        stateFile = configuredState;
        COMPLETED_SERVER_TICKS.set(0);
        activeServer = null;
        server = created;
        executor = pool;

        created.setExecutor(pool);
        created.createContext("/v1/ticks", GameTickHttpServer::handleTicks);
        created.start();

        Map<String, Object> ready = new LinkedHashMap<>();
        ready.put("protocol", "mcbench-game-ticks/v1");
        ready.put("adapterId", McBenchGameTickClient.MOD_ID);
        ready.put("adapterVersion", McBenchGameTickClient.VERSION);
        ready.put("sessionId", sessionId);
        ready.put("port", created.getAddress().getPort());
        ready.put("processId", ProcessHandle.current().pid());
        ready.put("readyUtc", java.time.Instant.now().toString());
        writeState(ready);
    }

    static void onServerStarted(MinecraftServer minecraftServer) {
        activeServer = minecraftServer;
        COMPLETED_SERVER_TICKS.set(0);
    }

    static void onServerTick(MinecraftServer minecraftServer) {
        if (activeServer == minecraftServer) {
            COMPLETED_SERVER_TICKS.incrementAndGet();
        }
    }

    static void onServerStopping(MinecraftServer minecraftServer) {
        if (activeServer == minecraftServer) {
            activeServer = null;
        }
    }

    static synchronized void stop() {
        HttpServer active = server;
        server = null;
        if (active != null) {
            active.stop(0);
        }
        ExecutorService pool = executor;
        executor = null;
        if (pool != null) {
            pool.shutdownNow();
        }
        activeServer = null;
        COMPLETED_SERVER_TICKS.set(0);
        token = "";
        sessionId = "";
        stateFile = null;
    }

    private static void handleTicks(HttpExchange exchange) throws IOException {
        try (exchange) {
            if (!authorized(exchange)) {
                send(exchange, 401, error("Unauthorized"));
                return;
            }
            if (!"GET".equalsIgnoreCase(exchange.getRequestMethod())) {
                send(exchange, 405, error("GET required"));
                return;
            }

            JsonObject result = new JsonObject();
            result.addProperty("adapterId", McBenchGameTickClient.MOD_ID);
            result.addProperty("adapterVersion", McBenchGameTickClient.VERSION);
            result.addProperty("sessionId", sessionId);
            result.addProperty("serverRunning", activeServer != null);
            result.addProperty("tickCount", COMPLETED_SERVER_TICKS.get());
            send(exchange, 200, result);
        }
    }

    private static boolean authorized(HttpExchange exchange) {
        String supplied = exchange.getRequestHeaders().getFirst("X-MCBench-Token");
        if (supplied == null || token.isEmpty()) {
            return false;
        }
        return MessageDigest.isEqual(
                supplied.getBytes(StandardCharsets.UTF_8),
                token.getBytes(StandardCharsets.UTF_8));
    }

    private static String requiredString(JsonObject object, String key) throws IOException {
        JsonElement value = object.get(key);
        if (value == null || value.isJsonNull() ||
                !value.isJsonPrimitive() || !value.getAsJsonPrimitive().isString()) {
            throw new IOException("A string property '" + key + "' is required.");
        }
        String result = value.getAsString();
        if (result.isBlank() || result.length() > 4096) {
            throw new IOException("Property '" + key + "' is empty or too long.");
        }
        return result;
    }

    private static void writeState(Map<String, Object> value) throws IOException {
        Path target = stateFile;
        if (target == null) {
            throw new IOException("The game-tick state file was not configured.");
        }
        Files.createDirectories(target.getParent());
        Path temporary = target.resolveSibling(target.getFileName() + ".tmp");
        Files.writeString(temporary, GSON.toJson(value), StandardCharsets.UTF_8);
        try {
            Files.move(temporary, target, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
        } catch (AtomicMoveNotSupportedException exception) {
            Files.move(temporary, target, StandardCopyOption.REPLACE_EXISTING);
        }
    }

    private static void send(HttpExchange exchange, int status, JsonObject body) throws IOException {
        byte[] bytes = GSON.toJson(body).getBytes(StandardCharsets.UTF_8);
        Headers headers = exchange.getResponseHeaders();
        headers.set("Content-Type", "application/json; charset=utf-8");
        headers.set("Cache-Control", "no-store");
        exchange.sendResponseHeaders(status, bytes.length);
        exchange.getResponseBody().write(bytes);
    }

    private static JsonObject error(String message) {
        JsonObject result = new JsonObject();
        result.addProperty("error", message);
        result.addProperty("sessionId", sessionId);
        return result;
    }
}
