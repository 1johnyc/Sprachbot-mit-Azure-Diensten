(() => {
  const chatForm = document.getElementById("chat-form");
  const chatInput = document.getElementById("chat-input");
  const chatMessages = document.getElementById("chat-messages");

  const voiceStatus = document.getElementById("voice-status");
  const voiceConnect = document.getElementById("voice-connect");
  const voiceDisconnect = document.getElementById("voice-disconnect");

  if (!chatForm || !chatInput || !chatMessages) {
    return;
  }

  let chatHistory = [];
  let chatBusy = false;
  let voiceClient = null;

  function appendMessage(role, text) {
    const bubble = document.createElement("div");
    bubble.className = `chat-bubble ${role === "user" ? "user" : "assistant"}`;
    bubble.textContent = text;
    chatMessages.appendChild(bubble);
    chatMessages.scrollTop = chatMessages.scrollHeight;
    return bubble;
  }

  function setVoiceStatus(message, isError = false) {
    if (!voiceStatus) {
      return;
    }

    voiceStatus.textContent = message;
    voiceStatus.classList.toggle("text-danger", isError);
  }

  async function sendChatMessage(message) {
    if (chatBusy) {
      return;
    }

    chatBusy = true;
    appendMessage("user", message);
    chatHistory.push({ role: "user", content: message });

    try {
      const response = await fetch("/chat", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ message, history: chatHistory.slice(0, -1) })
      });

      const data = await response.json();
      const reply = (data.reply || "Keine Antwort.").trim();
      appendMessage("assistant", reply);
      chatHistory.push({ role: "assistant", content: reply });
    } catch (error) {
      appendMessage("assistant", `Server nicht erreichbar: ${error?.message || error}`);
    } finally {
      chatBusy = false;
    }
  }

  chatForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const message = chatInput.value.trim();
    if (!message) {
      return;
    }

    chatInput.value = "";
    await sendChatMessage(message);
    chatInput.focus();
  });

  class VoiceClient {
    constructor(onTranscript, onStatus) {
      this.onTranscript = onTranscript;
      this.onStatus = onStatus;
      this.clientId = crypto.randomUUID();
      this.ws = null;
      this.audioContext = null;
      this.captureNode = null;
      this.playbackNode = null;
      this.mediaStream = null;
      this.active = false;
      this.pendingAssistantBubble = null;
    }

    async start(config) {
      if (this.active) {
        return;
      }

      this.audioContext = new AudioContext({ sampleRate: 24000 });
      await this.audioContext.audioWorklet.addModule("/js/audio-playback-worklet.js");
      await this.audioContext.audioWorklet.addModule("/js/audio-capture-worklet.js");

      this.playbackNode = new AudioWorkletNode(this.audioContext, "audio-playback-processor");
      this.playbackNode.connect(this.audioContext.destination);

      this.mediaStream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const source = this.audioContext.createMediaStreamSource(this.mediaStream);
      this.captureNode = new AudioWorkletNode(this.audioContext, "audio-capture-processor");
      this.captureNode.port.onmessage = (event) => {
        if (!this.ws || this.ws.readyState !== WebSocket.OPEN) {
          return;
        }

        const bytes = new Uint8Array(event.data.buffer);
        let binary = "";
        for (let i = 0; i < bytes.length; i += 1) {
          binary += String.fromCharCode(bytes[i]);
        }

        this.ws.send(JSON.stringify({ type: "audio_chunk", data: btoa(binary) }));
      };
      source.connect(this.captureNode);

      const protocol = window.location.protocol === "https:" ? "wss:" : "ws:";
      this.ws = new WebSocket(`${protocol}//${window.location.host}/voice/ws/${this.clientId}`);

      await new Promise((resolve, reject) => {
        this.ws.onopen = () => {
          this.ws.send(JSON.stringify({
            type: "start_session",
            mode: config.mode || "agent",
            voice: config.voice,
            agent_name: config.agentName,
            project: config.project,
            agent_version: config.agentVersion,
            proactive_greeting: true,
            greeting_type: "llm"
          }));
          resolve();
        };
        this.ws.onerror = () => reject(new Error("Sprachverbindung fehlgeschlagen."));
      });

      this.ws.onmessage = (event) => this.handleMessage(JSON.parse(event.data));
      this.ws.onclose = () => this.onStatus("Sprachsitzung beendet.");
      this.active = true;
    }

    handleMessage(message) {
      if (message.type === "status") {
        const label = {
          listening: "Hoert zu...",
          thinking: "Denkt nach...",
          speaking: "Spricht..."
        }[message.state];
        if (label) {
          this.onStatus(label);
        }
        return;
      }

      if (message.type === "audio_data" && message.data) {
        const binary = atob(message.data);
        const bytes = new Uint8Array(binary.length);
        for (let i = 0; i < binary.length; i += 1) {
          bytes[i] = binary.charCodeAt(i);
        }
        this.playbackNode.port.postMessage(bytes.buffer);
        return;
      }

      if (message.type === "stop_playback") {
        this.playbackNode.port.postMessage(null);
        return;
      }

      if (message.type === "transcript" && message.text) {
        this.onTranscript(message.role, message.text, !!message.isFinal);
        return;
      }

      if (message.type === "error") {
        this.onStatus(message.message || "Sprachfehler.", true);
      }
    }

    async stop() {
      if (this.ws && this.ws.readyState === WebSocket.OPEN) {
        this.ws.send(JSON.stringify({ type: "stop_session" }));
        this.ws.close();
      }

      this.mediaStream?.getTracks().forEach((track) => track.stop());
      this.captureNode?.disconnect();
      this.playbackNode?.disconnect();

      if (this.audioContext) {
        await this.audioContext.close();
      }

      this.ws = null;
      this.audioContext = null;
      this.captureNode = null;
      this.playbackNode = null;
      this.mediaStream = null;
      this.active = false;
      this.pendingAssistantBubble = null;
    }
  }

  function handleVoiceTranscript(client, role, text, isFinal) {
    if (role === "user" && isFinal) {
      appendMessage("user", text);
      chatHistory.push({ role: "user", content: text });
      return;
    }

    if (role === "assistant") {
      if (!client.pendingAssistantBubble) {
        client.pendingAssistantBubble = appendMessage("assistant", text);
      } else {
        client.pendingAssistantBubble.textContent = text;
      }

      if (isFinal) {
        chatHistory.push({ role: "assistant", content: text });
        client.pendingAssistantBubble = null;
      }
    }
  }

  async function initVoice() {
    if (!voiceConnect || !voiceDisconnect) {
      return;
    }

    try {
      const response = await fetch("/voice/config");
      const config = await response.json();

      if (!config.voiceConfigured) {
        setVoiceStatus("Sprache ist auf dem Server nicht konfiguriert.", true);
        voiceConnect.disabled = true;
        voiceDisconnect.disabled = true;
        return;
      }

      voiceConnect.addEventListener("click", async () => {
        if (!voiceClient) {
          voiceClient = new VoiceClient(
            (role, text, isFinal) => handleVoiceTranscript(voiceClient, role, text, isFinal),
            (message, isError = false) => setVoiceStatus(message, isError)
          );
        }

        try {
          voiceConnect.disabled = true;
          setVoiceStatus("Sprachsitzung wird gestartet...");
          await voiceClient.start(config);
          setVoiceStatus("Sprache bereit.");
          voiceDisconnect.disabled = false;
        } catch (error) {
          setVoiceStatus(error?.message || "Sprachstart fehlgeschlagen.", true);
          voiceConnect.disabled = false;
        }
      });

      voiceDisconnect.addEventListener("click", async () => {
        if (!voiceClient || !voiceClient.active) {
          return;
        }

        await voiceClient.stop();
        setVoiceStatus("Sprache gestoppt.");
        voiceConnect.disabled = false;
        voiceDisconnect.disabled = true;
      });

      voiceDisconnect.disabled = true;
      setVoiceStatus("Zum Sprechen klicken Sie auf \"Verbinden\".");
    } catch {
      setVoiceStatus("Sprachkonfiguration nicht verfuegbar.", true);
      voiceConnect.disabled = true;
      voiceDisconnect.disabled = true;
    }
  }

  async function initChat() {
    try {
      const response = await fetch("/health");
      const health = await response.json();
      if (!health.foundryConfigured) {
        appendMessage("assistant", "Text-Chat ist erst verfuegbar, wenn Foundry konfiguriert ist.");
      }
    } catch {
      appendMessage("assistant", "Der Health-Endpunkt des Backends ist nicht erreichbar.");
    }
  }

  initVoice();
  initChat();
})();
