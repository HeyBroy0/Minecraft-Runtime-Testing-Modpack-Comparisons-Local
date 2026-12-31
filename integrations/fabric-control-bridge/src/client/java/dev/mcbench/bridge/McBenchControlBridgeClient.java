package dev.mcbench.bridge;

import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.fabric.api.client.event.lifecycle.v1.ClientLifecycleEvents;
import net.fabricmc.loader.api.FabricLoader;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.nio.file.Path;

public final class McBenchControlBridgeClient implements ClientModInitializer {
    public static final String MOD_ID = "mcbench_control_bridge";
    public static final String VERSION = "0.2.0";
    private static final Logger LOGGER = LoggerFactory.getLogger(MOD_ID);

    @Override
    public void onInitializeClient() {
        Path gameDirectory = FabricLoader.getInstance().getGameDir();
        ClientLifecycleEvents.CLIENT_STARTED.register(client -> {
            try {
                ControlHttpServer.start(gameDirectory, client);
            } catch (Exception exception) {
                LOGGER.error("MCBench Control Bridge could not start its local control endpoint.", exception);
            }
        });
        ClientLifecycleEvents.CLIENT_STOPPING.register(client -> ControlHttpServer.stop());
        LOGGER.info("MCBench Control Bridge {} loaded.", VERSION);
    }
}
