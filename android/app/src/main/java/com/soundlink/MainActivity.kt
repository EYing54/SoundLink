package com.soundlink

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.lifecycle.ViewModelProvider
import kotlinx.coroutines.flow.collectLatest

class MainActivity : ComponentActivity() {
    private val remote by lazy { ViewModelProvider(this)[RemoteViewModel::class.java] }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            val vm = remote
            SoundLinkTheme(vm.options) {
                val snackbar = remember { SnackbarHostState() }
                LaunchedEffect(vm) {
                    vm.messages.collectLatest { snackbar.showSnackbar(it) }
                }
                Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.surface)
                    .windowInsetsPadding(WindowInsets.safeDrawing)) {
                    Player(vm)
                    SnackbarHost(snackbar, Modifier.align(Alignment.BottomCenter))
                }
                RemotePanel(vm)
            }
        }
    }

    override fun onStart() {
        super.onStart()
        remote.onVisible()
    }

    override fun onStop() {
        if (!isChangingConfigurations) remote.onHidden()
        super.onStop()
    }
}
