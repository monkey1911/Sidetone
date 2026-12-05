// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import com.atak.plugins.impl.AbstractPlugin
import com.atak.plugins.impl.PluginContextProvider
import gov.tak.api.plugin.IServiceController

/** ATAK 5.x entry point named in assets/plugin.xml; AbstractPlugin drives the map component's lifecycle. */
class SidetonePlugin(controller: IServiceController) : AbstractPlugin(
    controller,
    PluginTool(controller.getService(PluginContextProvider::class.java).pluginContext),
    SidetoneMapComponent(),
)
