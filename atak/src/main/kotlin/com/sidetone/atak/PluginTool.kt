// SPDX-License-Identifier: AGPL-3.0-only
package com.sidetone.atak

import android.content.Context
import com.atak.plugins.impl.AbstractPluginTool

/** Toolbar button; its action opens the Sidetone pane. */
class PluginTool(context: Context) : AbstractPluginTool(
    context,
    "Sidetone",
    "Sidetone",
    context.resources.getDrawable(android.R.drawable.ic_btn_speak_now, null),
    ConsoleDropDown.SHOW,
)
