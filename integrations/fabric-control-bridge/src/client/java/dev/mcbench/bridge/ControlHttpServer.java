package dev.mcbench.bridge;

import com.google.gson.Gson;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.sun.net.httpserver.Headers;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import net.minecraft.client.Minecraft;
import net.minecraft.client.multiplayer.ClientLevel;
import net.minecraft.client.multiplayer.MultiPlayerGameMode;
import net.minecraft.client.player.LocalPlayer;
import net.minecraft.core.BlockPos;
import net.minecraft.core.Direction;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.InteractionResult;
import net.minecraft.world.level.ClipContext;
import net.minecraft.world.level.block.state.BlockState;
import net.minecraft.world.level.block.state.properties.Property;
import net.minecraft.world.phys.BlockHitResult;
import net.minecraft.world.phys.HitResult;
import net.minecraft.world.phys.Vec3;

import java.io.IOException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.nio.file.AtomicMoveNotSupportedException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.logging.Level;

final class ControlHttpServer {
    private static final Gson GSON = new Gson();
    private static final int MAX_REQUEST_BYTES = 16 * 1024;
    private static final long CLIENT_THREAD_TIMEOUT_SECONDS = 12;
    private static final String CONFIG_RELATIVE_PATH = "config/mcbench-control/bridge.json";
    private static volatile HttpServer server;
    private static volatile ExecutorService executor;
    private static volatile String token = "";
    private static volatile String sessionId = "";
    private static volatile Path stateFile;
    private static volatile String openFailure;

    private ControlHttpServer() {
    }

    static synchronized void start(Path gameDirectory, Minecraft client) throws IOException {
        if (server != null) {
            return;
        }

        Path configPath = gameDirectory.resolve(CONFIG_RELATIVE_PATH);
        if (!Files.isRegularFile(configPath)) {
            // The mod may remain installed in an instance used outside MCBench. It is inert unless
            // MCBench places an authenticated, run-scoped configuration file.
            return;
        }

        JsonObject config = JsonParser.parseString(Files.readString(configPath, StandardCharsets.UTF_8)).getAsJsonObject();
        String configuredSessionId;
        String configuredToken;
        Path configuredStateFile;
        try {
            configuredSessionId = requiredString(config, "sessionId");
            configuredToken = requiredString(config, "token");
            configuredStateFile = Path.of(requiredString(config, "stateFile")).toAbsolutePath().normalize();
        } catch (RequestFailure failure) {
            throw new IOException("The staged MCBench Control Bridge configuration is invalid.", failure);
        }
        if (!configuredSessionId.matches("[A-Za-z0-9._-]{8,100}") || configuredToken.length() < 48) {
            throw new IOException("MCBench bridge session configuration is malformed.");
        }

        HttpServer created = HttpServer.create(new InetSocketAddress(InetAddress.getByName("127.0.0.1"), 0), 0);
        ExecutorService pool = Executors.newFixedThreadPool(3, runnable -> {
            Thread thread = new Thread(runnable, "MCBench-ControlBridge-HTTP");
            thread.setDaemon(true);
            return thread;
        });

        sessionId = configuredSessionId;
        token = configuredToken;
        stateFile = configuredStateFile;
        server = created;
        executor = pool;

        created.setExecutor(pool);
        created.createContext("/v1/status", exchange -> handle(exchange, "GET", () -> status(client)));
        created.createContext("/v1/open-world", exchange -> handle(exchange, "POST", () -> openWorld(client, readBody(exchange))));
        created.createContext("/v1/block", exchange -> handle(exchange, "GET", () -> readBlock(client, exchange)));
        created.createContext("/v1/player/position-for-block", exchange -> handle(exchange, "POST", () -> positionPlayer(client, readBody(exchange))));
        created.createContext("/v1/block/interact", exchange -> handle(exchange, "POST", () -> interactBlock(client, readBody(exchange))));
        created.createContext("/v1/close", exchange -> handle(exchange, "POST", () -> closeClient(client)));
        created.start();

        Map<String, Object> ready = new LinkedHashMap<>();
        ready.put("protocol", "mcbench-control/v1");
        ready.put("bridgeId", McBenchControlBridgeClient.MOD_ID);
        ready.put("bridgeVersion", McBenchControlBridgeClient.VERSION);
        ready.put("sessionId", sessionId);
        ready.put("port", created.getAddress().getPort());
        ready.put("processId", ProcessHandle.current().pid());
        ready.put("readyUtc", java.time.Instant.now().toString());
        writeState(ready);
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
        token = "";
        sessionId = "";
        stateFile = null;
        openFailure = null;
    }

    private static void handle(HttpExchange exchange, String method, CheckedSupplier<JsonObject> action) throws IOException {
        try (exchange) {
            if (!authorized(exchange)) {
                send(exchange, 401, error("Unauthorized"));
                return;
            }
            if (!method.equalsIgnoreCase(exchange.getRequestMethod())) {
                send(exchange, 405, error(method + " required"));
                return;
            }
            try {
                send(exchange, 200, action.get());
            } catch (RequestFailure failure) {
                send(exchange, failure.status, error(failure.getMessage()));
            } catch (TimeoutException timeout) {
                send(exchange, 504, error("Minecraft client thread did not respond before the control timeout."));
            } catch (Exception exception) {
                send(exchange, 500, error(exception.getClass().getSimpleName() + ": " + exception.getMessage()));
            }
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

    private static JsonObject status(Minecraft client) throws Exception {
        return onClient(client, () -> {
            JsonObject result = new JsonObject();
            result.addProperty("bridgeId", McBenchControlBridgeClient.MOD_ID);
            result.addProperty("bridgeVersion", McBenchControlBridgeClient.VERSION);
            result.addProperty("sessionId", sessionId);
            result.addProperty("clientStarted", true);
            result.addProperty("inWorld", client.level != null && client.player != null);
            result.addProperty("singleplayer", client.getSingleplayerServer() != null);
            result.addProperty("playerPresent", client.player != null);

            if (client.level != null) {
                result.addProperty("dimension", client.level.dimension().identifier().toString());
            }
            if (client.player != null) {
                result.addProperty("playerX", client.player.getX());
                result.addProperty("playerY", client.player.getY());
                result.addProperty("playerZ", client.player.getZ());
            }
            if (client.getSingleplayerServer() != null) {
                result.addProperty("worldName", client.getSingleplayerServer().getWorldData().getLevelName());
            } else {
                result.add("worldName", null);
            }
            if (openFailure != null) {
                result.addProperty("openFailure", openFailure);
            }
            return result;
        });
    }

    private static JsonObject openWorld(Minecraft client, JsonObject body) throws Exception {
        String worldName = requiredString(body, "worldName");
        if (!safeWorldName(worldName)) {
            throw new RequestFailure(400, "worldName must be a single Minecraft save-folder name.");
        }
        return onClient(client, () -> {
            if (client.level != null) {
                throw new RequestFailure(409, "The client is already in a world.");
            }
            Path saves = client.gameDirectory.toPath().resolve("saves");
            var storage = net.minecraft.world.level.storage.LevelStorageSource.createDefault(saves);
            if (!storage.levelExists(worldName)) {
                throw new RequestFailure(404, "The requested single-player save does not exist.");
            }
            openFailure = null;
            client.createWorldOpenFlows().openWorld(worldName,
                    () -> openFailure = "Minecraft reported a failure while opening save '" + worldName + "'.");
            JsonObject result = new JsonObject();
            result.addProperty("accepted", true);
            result.addProperty("worldName", worldName);
            return result;
        });
    }

    private static JsonObject readBlock(Minecraft client, HttpExchange exchange) throws Exception {
        int x = integerQuery(exchange, "x");
        int y = integerQuery(exchange, "y");
        int z = integerQuery(exchange, "z");
        return onClient(client, () -> blockState(client.level, new BlockPos(x, y, z)));
    }

    private static JsonObject positionPlayer(Minecraft client, JsonObject body) throws Exception {
        int x = requiredInt(body, "x");
        int y = requiredInt(body, "y");
        int z = requiredInt(body, "z");
        String expectedBlock = requiredString(body, "expectedBlock");
        return onClient(client, () -> {
            requireSingleplayerWorld(client);
            MinecraftServer server = client.getSingleplayerServer();
            ServerLevel level = server.getLevel(client.level.dimension());
            LocalPlayer localPlayer = client.player;
            ServerPlayer serverPlayer = server.getPlayerList().getPlayer(localPlayer.getUUID());
            if (level == null || serverPlayer == null) {
                throw new RequestFailure(409, "The integrated-server player is not available.");
            }

            BlockPos target = new BlockPos(x, y, z);
            BlockState targetState = level.getBlockState(target);
            String actualBlock = BuiltInRegistries.BLOCK.getKey(targetState.getBlock()).toString();
            if (!expectedBlock.equals(actualBlock)) {
                throw new RequestFailure(409, "Expected block " + expectedBlock + " but found " + actualBlock + ".");
            }
            List<int[]> offsets = List.of(
                    new int[]{0, 0, -1}, new int[]{1, 0, 0}, new int[]{-1, 0, 0}, new int[]{0, 0, 1},
                    new int[]{1, 0, -1}, new int[]{-1, 0, -1}, new int[]{1, 0, 1}, new int[]{-1, 0, 1},
                    new int[]{0, 0, -2}, new int[]{2, 0, 0}, new int[]{-2, 0, 0}, new int[]{0, 0, 2});
            for (int[] offset : offsets) {
                BlockPos support = target.offset(offset[0], 0, offset[2]);
                BlockPos feet = support.above();
                BlockPos head = feet.above();
                BlockState supportState = level.getBlockState(support);
                if (supportState.getCollisionShape(level, support).isEmpty()) {
                    continue;
                }
                if (!level.getBlockState(feet).getCollisionShape(level, feet).isEmpty() ||
                        !level.getBlockState(head).getCollisionShape(level, head).isEmpty()) {
                    continue;
                }

                double px = support.getX() + 0.5;
                double py = support.getY() + 1.0;
                double pz = support.getZ() + 0.5;
                Vec3 eyes = new Vec3(px, py + serverPlayer.getEyeHeight(), pz);
                Vec3 targetPoint = new Vec3(x + 0.5, y + 0.875, z + 0.5);
                if (eyes.distanceToSqr(targetPoint) > 20.25) {
                    continue;
                }

                double dx = targetPoint.x - px;
                double dz = targetPoint.z - pz;
                float yaw = (float) (Math.toDegrees(Math.atan2(-dx, dz)));
                float pitch = (float) (-Math.toDegrees(Math.atan2(targetPoint.y - eyes.y, Math.sqrt(dx * dx + dz * dz))));
                serverPlayer.connection.teleport(px, py, pz, yaw, pitch);

                JsonObject result = new JsonObject();
                result.addProperty("positioned", true);
                result.addProperty("targetBlock", actualBlock);
                result.addProperty("x", px);
                result.addProperty("y", py);
                result.addProperty("z", pz);
                result.addProperty("yaw", yaw);
                result.addProperty("pitch", pitch);
                result.addProperty("distance", Math.sqrt(eyes.distanceToSqr(targetPoint)));
                result.addProperty("supportBlock", BuiltInRegistries.BLOCK.getKey(supportState.getBlock()).toString());
                return result;
            }
            throw new RequestFailure(422, "No safe standing position adjacent to the target lever is available within normal block-interaction reach.");
        });
    }

    private static JsonObject interactBlock(Minecraft client, JsonObject body) throws Exception {
        int x = requiredInt(body, "x");
        int y = requiredInt(body, "y");
        int z = requiredInt(body, "z");
        String expectedBlock = requiredString(body, "expectedBlock");
        String expectedState = optionalString(body, "expectedState", "");
        Direction face = parseDirection(optionalString(body, "face", "up"));

        return onClient(client, () -> {
            requireSingleplayerWorld(client);
            BlockPos pos = new BlockPos(x, y, z);
            JsonObject before = blockState(client.level, pos);
            requireBlockState(before, expectedBlock, expectedState);

            // Use an empty hotbar slot so a held item cannot override the ordinary lever interaction.
            int emptySlot = -1;
            for (int slot = 0; slot < 9; slot++) {
                if (client.player.getInventory().getItem(slot).isEmpty()) {
                    emptySlot = slot;
                    break;
                }
            }
            if (emptySlot < 0) {
                throw new RequestFailure(409, "No empty hotbar slot is available; MCBench will not risk placing or using a held item on the lever.");
            }
            client.player.getInventory().setSelectedSlot(emptySlot);

            Vec3 hitPoint = switch (face) {
                case UP -> new Vec3(x + 0.5, y + 0.875, z + 0.5);
                case DOWN -> new Vec3(x + 0.5, y + 0.125, z + 0.5);
                case NORTH -> new Vec3(x + 0.5, y + 0.5, z + 0.125);
                case SOUTH -> new Vec3(x + 0.5, y + 0.5, z + 0.875);
                case WEST -> new Vec3(x + 0.125, y + 0.5, z + 0.5);
                case EAST -> new Vec3(x + 0.875, y + 0.5, z + 0.5);
            };
            BlockHitResult hit = new BlockHitResult(hitPoint, face, pos, false);
            MultiPlayerGameMode gameMode = client.gameMode;
            if (gameMode == null) {
                throw new RequestFailure(409, "Minecraft client interaction manager is unavailable.");
            }
            InteractionResult interaction = gameMode.useItemOn(client.player, InteractionHand.MAIN_HAND, hit);

            JsonObject result = new JsonObject();
            result.addProperty("accepted", interaction.consumesAction());
            result.addProperty("interactionResult", interaction.toString());
            result.add("before", before);
            return result;
        });
    }

    private static JsonObject blockState(ClientLevel level, BlockPos pos) throws RequestFailure {
        if (level == null) {
            throw new RequestFailure(409, "No single-player world is loaded.");
        }
        if (!level.hasChunkAt(pos)) {
            throw new RequestFailure(409, "The target block's chunk is not loaded.");
        }
        BlockState state = level.getBlockState(pos);
        JsonObject result = new JsonObject();
        result.addProperty("x", pos.getX());
        result.addProperty("y", pos.getY());
        result.addProperty("z", pos.getZ());
        result.addProperty("block", BuiltInRegistries.BLOCK.getKey(state.getBlock()).toString());
        JsonObject properties = new JsonObject();
        for (Property<?> property : state.getProperties()) {
            Comparable<?> value = state.getValue(property);
            properties.addProperty(property.getName(), value.toString());
        }
        result.add("properties", properties);
        return result;
    }

    private static void requireBlockState(JsonObject actual, String expectedBlock, String expectedState) throws RequestFailure {
        if (!expectedBlock.equals(actual.get("block").getAsString())) {
            throw new RequestFailure(409, "Expected block " + expectedBlock + " but found " + actual.get("block").getAsString() + ".");
        }
        if (!expectedState.isBlank()) {
            String[] pairs = expectedState.split(",");
            JsonObject properties = actual.getAsJsonObject("properties");
            for (String pair : pairs) {
                String[] parts = pair.split("=", 2);
                if (parts.length != 2 || !properties.has(parts[0].trim()) ||
                        !parts[1].trim().equals(properties.get(parts[0].trim()).getAsString())) {
                    throw new RequestFailure(409, "Block state precondition '" + pair + "' was not satisfied.");
                }
            }
        }
    }

    private static void requireSingleplayerWorld(Minecraft client) throws RequestFailure {
        if (client.player == null || client.level == null || client.getSingleplayerServer() == null) {
            throw new RequestFailure(409, "A loaded single-player world is required.");
        }
    }

    private static JsonObject closeClient(Minecraft client) {
        client.execute(client::stop);
        JsonObject result = new JsonObject();
        result.addProperty("closeScheduled", true);
        return result;
    }

    private static <T> T onClient(Minecraft client, CheckedSupplier<T> operation) throws Exception {
        CompletableFuture<T> future = new CompletableFuture<>();
        client.execute(() -> {
            try {
                future.complete(operation.get());
            } catch (Throwable throwable) {
                future.completeExceptionally(throwable);
            }
        });
        try {
            return future.get(CLIENT_THREAD_TIMEOUT_SECONDS, TimeUnit.SECONDS);
        } catch (java.util.concurrent.ExecutionException executionException) {
            Throwable cause = executionException.getCause();
            if (cause instanceof Exception exception) {
                throw exception;
            }
            throw new RuntimeException(cause);
        }
    }

    private static String requiredString(JsonObject object, String key) throws RequestFailure {
        JsonElement value = object.get(key);
        if (value == null || value.isJsonNull() || !value.isJsonPrimitive() || !value.getAsJsonPrimitive().isString()) {
            throw new RequestFailure(400, "A string property '" + key + "' is required.");
        }
        String text = value.getAsString();
        if (text.isBlank() || text.length() > 256) {
            throw new RequestFailure(400, "Property '" + key + "' is empty or too long.");
        }
        return text;
    }

    private static int requiredInt(JsonObject object, String key) throws RequestFailure {
        JsonElement value = object.get(key);
        if (value == null || !value.isJsonPrimitive() || !value.getAsJsonPrimitive().isNumber()) {
            throw new RequestFailure(400, "An integer property '" + key + "' is required.");
        }
        try {
            return value.getAsInt();
        } catch (Exception exception) {
            throw new RequestFailure(400, "Property '" + key + "' is not an integer.");
        }
    }

    private static String optionalString(JsonObject object, String key, String fallback) throws RequestFailure {
        return object.has(key) && !object.get(key).isJsonNull() ? requiredString(object, key) : fallback;
    }

    private static int integerQuery(HttpExchange exchange, String key) throws RequestFailure {
        var query = exchange.getRequestURI().getRawQuery();
        if (query == null) {
            throw new RequestFailure(400, "Query property '" + key + "' is required.");
        }
        for (String pair : query.split("&")) {
            String[] parts = pair.split("=", 2);
            if (parts.length == 2 && parts[0].equals(key)) {
                try {
                    return Integer.parseInt(parts[1]);
                } catch (NumberFormatException exception) {
                    throw new RequestFailure(400, "Query property '" + key + "' must be an integer.");
                }
            }
        }
        throw new RequestFailure(400, "Query property '" + key + "' is required.");
    }

    private static Direction parseDirection(String value) throws RequestFailure {
        try {
            return Direction.valueOf(value.toUpperCase(java.util.Locale.ROOT));
        } catch (IllegalArgumentException exception) {
            throw new RequestFailure(400, "Unsupported block face '" + value + "'.");
        }
    }

    private static boolean safeWorldName(String worldName) {
        return !worldName.isBlank() && worldName.length() <= 100 &&
                !worldName.contains("/") && !worldName.contains("\\") &&
                !worldName.equals(".") && !worldName.equals("..");
    }

    private static JsonObject readBody(HttpExchange exchange) throws IOException, RequestFailure {
        byte[] bytes = exchange.getRequestBody().readNBytes(MAX_REQUEST_BYTES + 1);
        if (bytes.length == 0 || bytes.length > MAX_REQUEST_BYTES) {
            throw new RequestFailure(400, "Request body is empty or too large.");
        }
        return JsonParser.parseString(new String(bytes, StandardCharsets.UTF_8)).getAsJsonObject();
    }

    private static void writeState(Map<String, Object> value) throws IOException {
        Path target = stateFile;
        if (target == null) {
            throw new IOException("Bridge state file was not configured.");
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

    private static final class RequestFailure extends Exception {
        private final int status;
        private RequestFailure(int status, String message) {
            super(message);
            this.status = status;
        }
    }

    @FunctionalInterface
    private interface CheckedSupplier<T> {
        T get() throws Exception;
    }
}
