package dev.mcbench.ticks;

import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.fabric.api.client.event.lifecycle.v1.ClientLifecycleEvents;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerLifecycleEvents;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerTickEvents;
import net.fabricmc.loader.api.FabricLoader;
import net.minecraft.server.MinecraftServer;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.nio.file.Path;

public final class McBenchGameTickClient implements ClientModInitializer {
    public static final String MOD_ID = "mcbench_game_tick_adapter";
    public static final String VERSION = "0.1.0";
    private static final Logger LOGGER = LoggerFactory.getLogger(MOD_ID);

    @Override
    public void onInitializeClient() {
        Path gameDirectory = FabricLoader.getInstance().getGameDir();

        // These events count completed integrated-server ticks, not wall-clock estimates.
        ServerLifecycleEvents.SERVER_STARTED.register(GameTickHttpServer::onServerStarted);
        ServerTickEvents.END_SERVER_TICK.register(GameTickHttpServer::onServerTick);
        ServerLifecycleEvents.SERVER_STOPPING.register(GameTickHttpServer::onServerStopping);

        ClientLifecycleEvents.CLIENT_STARTED.register(client -> {
            try {
                GameTickHttpServer.start(gameDirectory);
            } catch (Exception exception) {
                LOGGER.error("MCBench Game Tick Adapter could not start its local endpoint.", exception);
            }
        });
        ClientLifecycleEvents.CLIENT_STOPPING.register(client -> GameTickHttpServer.stop());

        LOGGER.info("MCBench Fabric Game Tick Adapter {} loaded.", VERSION);
    }
}
