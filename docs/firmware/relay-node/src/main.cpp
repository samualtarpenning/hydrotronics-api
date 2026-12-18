// Four-channel relay node. Most cheap relay boards are active-low: HIGH is off.
// Every channel boots OFF. A durationSec on a command is a local backstop so the
// coil drops out even if Wi-Fi dies before the server sends the revert.
//
// Channels: 0 lights, 1 pump, 2 circulation fan, 3 exhaust.

#include <Arduino.h>
#include <ESP8266WiFi.h>
#include <ESP8266WebServer.h>
#include <ArduinoJson.h>

static const char *kWifiSsid = "Greenhouse";
static const char *kWifiPassword = "change-me";
static const char *kDeviceKey = "change-me";
static const char *kFirmware = "relay-0.1.0";
static const uint8_t kPins[4] = {D1, D2, D5, D6};
static const bool kActiveLow = true;
static const unsigned long kMaxOnMs = 15UL * 60UL * 1000UL;

struct Channel {
  bool on;
  unsigned long offAtMs;
};

Channel gChannels[4];
ESP8266WebServer http(80);

void drive(int index, bool on) {
  if (index < 0 || index > 3) {
    return;
  }
  gChannels[index].on = on;
  gChannels[index].offAtMs = 0;
  digitalWrite(kPins[index], (on ^ kActiveLow) ? HIGH : LOW);
}

void apply(int index, bool on, int durationSec) {
  drive(index, on);
  if (on && durationSec > 0) {
    gChannels[index].offAtMs = millis() + (unsigned long)durationSec * 1000UL;
  } else if (on && kMaxOnMs > 0) {
    gChannels[index].offAtMs = millis() + kMaxOnMs;
  }
}

void expire() {
  unsigned long now = millis();
  for (int i = 0; i < 4; i++) {
    if (gChannels[i].on && gChannels[i].offAtMs != 0 && (long)(now - gChannels[i].offAtMs) >= 0) {
      drive(i, false);
    }
  }
}

String statusJson() {
  String body = "{";
  body += "\"firmware\":\"" + String(kFirmware) + "\",";
  body += "\"mac\":\"" + WiFi.macAddress() + "\",";
  body += "\"uptimeSec\":" + String(millis() / 1000) + ",";
  body += "\"rssi\":" + String(WiFi.RSSI()) + ",";
  body += "\"ip\":\"" + WiFi.localIP().toString() + "\",";
  body += "\"relays\":[";
  for (int i = 0; i < 4; i++) {
    if (i) body += ",";
    body += "{\"n\":" + String(i) + ",\"on\":" + String(gChannels[i].on ? "true" : "false") + "}";
  }
  body += "]}";
  return body;
}

bool authorized() {
  return http.header("X-Device-Key") == kDeviceKey;
}

void setup() {
  Serial.begin(115200);
  for (int i = 0; i < 4; i++) {
    pinMode(kPins[i], OUTPUT);
    drive(i, false);
  }
  WiFi.mode(WIFI_STA);
  WiFi.begin(kWifiSsid, kWifiPassword);
  http.on("/api/status", HTTP_GET, []() {
    if (!authorized()) {
      http.send(401, "application/json", "{\"error\":\"unauthorized\"}");
      return;
    }
    http.send(200, "application/json", statusJson());
  });
  http.onNotFound([]() {
    if (!authorized()) {
      http.send(401, "application/json", "{\"error\":\"unauthorized\"}");
      return;
    }
    String path = http.uri();
    if (http.method() != HTTP_POST || !path.startsWith("/api/relay/")) {
      http.send(404, "application/json", "{\"error\":\"not found\"}");
      return;
    }
    int index = path.substring(11).toInt();
    JsonDocument doc;
    if (deserializeJson(doc, http.arg("plain"))) {
      http.send(400, "application/json", "{\"error\":\"bad json\"}");
      return;
    }
    bool on = doc["on"] | false;
    int duration = doc["durationSec"] | 0;
    apply(index, on, duration);
    http.send(200, "application/json", statusJson());
  });
  http.begin();
}

void loop() {
  expire();
  if (WiFi.status() != WL_CONNECTED) {
    WiFi.begin(kWifiSsid, kWifiPassword);
    delay(500);
    return;
  }
  http.handleClient();
}
