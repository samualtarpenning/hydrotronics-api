// DHT11 canopy node. One read per second maximum. Failures are reported as null
// plus an error string; the server stores no numeric sample for those.
//
// DHT11 is about ±2 °C and ±5 % RH, and it only covers 0–50 °C and 20–80 % RH.
// A DHT22 or SHT31 on the same data pin is a drop-in upgrade; change the DHT
// type constant and widen the physical limits in the server sensor row.

#include <Arduino.h>
#include <ESP8266WiFi.h>
#include <ESP8266WebServer.h>
#include <ESP8266HTTPClient.h>
#include <WiFiClient.h>
#include <DHT.h>

static const char *kWifiSsid = "Greenhouse";
static const char *kWifiPassword = "change-me";
static const char *kServer = "http://192.168.1.50:8080";
static const char *kDeviceId = "11111111-1111-4111-8111-111111111111";
static const char *kDeviceKey = "change-me";
static const char *kFirmware = "sensor-0.1.0";
static const uint8_t kDhtPin = D4;
static const unsigned long kReadIntervalMs = 5000;
static const unsigned long kPushIntervalMs = 5000;

DHT dht(kDhtPin, DHT11);
ESP8266WebServer http(80);
WiFiClient client;

float gTemp = NAN;
float gHumidity = NAN;
String gError;
unsigned long gLastReadMs = 0;

bool readClimate() {
  unsigned long now = millis();
  if (gLastReadMs != 0 && now - gLastReadMs < 1000) {
    return gError.length() == 0;
  }
  gLastReadMs = now;
  float humidity = dht.readHumidity();
  float temp = dht.readTemperature();
  if (isnan(humidity) || isnan(temp)) {
    gTemp = NAN;
    gHumidity = NAN;
    gError = "dht read failed";
    return false;
  }
  gTemp = temp;
  gHumidity = humidity;
  gError = "";
  return true;
}

String readingsJson() {
  readClimate();
  String body = "{\"readings\":[";
  if (gError.length() == 0) {
    body += "{\"metric\":\"temperature\",\"value\":" + String(gTemp, 1) + ",\"unit\":\"C\"},";
    body += "{\"metric\":\"humidity\",\"value\":" + String(gHumidity, 1) + ",\"unit\":\"%\"}";
  } else {
    body += "{\"metric\":\"temperature\",\"value\":null,\"error\":\"" + gError + "\"},";
    body += "{\"metric\":\"humidity\",\"value\":null,\"error\":\"" + gError + "\"}";
  }
  body += "]}";
  return body;
}

String statusJson() {
  String body = "{";
  body += "\"firmware\":\"" + String(kFirmware) + "\",";
  body += "\"mac\":\"" + WiFi.macAddress() + "\",";
  body += "\"uptimeSec\":" + String(millis() / 1000) + ",";
  body += "\"rssi\":" + String(WiFi.RSSI()) + ",";
  body += "\"ip\":\"" + WiFi.localIP().toString() + "\"";
  body += "}";
  return body;
}

bool authorized() {
  return http.header("X-Device-Key") == kDeviceKey;
}

void setup() {
  Serial.begin(115200);
  dht.begin();
  WiFi.mode(WIFI_STA);
  WiFi.begin(kWifiSsid, kWifiPassword);
  http.on("/api/status", HTTP_GET, []() {
    if (!authorized()) {
      http.send(401, "application/json", "{\"error\":\"unauthorized\"}");
      return;
    }
    http.send(200, "application/json", statusJson());
  });
  http.on("/api/sensors", HTTP_GET, []() {
    if (!authorized()) {
      http.send(401, "application/json", "{\"error\":\"unauthorized\"}");
      return;
    }
    http.send(200, "application/json", readingsJson());
  });
  http.begin();
}

void push() {
  if (WiFi.status() != WL_CONNECTED) {
    return;
  }
  HTTPClient httpClient;
  String base = String(kServer) + "/api/devices/" + kDeviceId;
  httpClient.begin(client, base + "/heartbeat");
  httpClient.addHeader("Content-Type", "application/json");
  httpClient.addHeader("X-Device-Key", kDeviceKey);
  httpClient.POST(statusJson());
  httpClient.end();

  httpClient.begin(client, base + "/readings");
  httpClient.addHeader("Content-Type", "application/json");
  httpClient.addHeader("X-Device-Key", kDeviceKey);
  httpClient.POST(readingsJson());
  httpClient.end();
}

void loop() {
  if (WiFi.status() != WL_CONNECTED) {
    WiFi.begin(kWifiSsid, kWifiPassword);
    delay(500);
    return;
  }
  http.handleClient();
  static unsigned long lastPush = 0;
  unsigned long now = millis();
  if (now - lastPush >= kPushIntervalMs) {
    lastPush = now;
    push();
  }
  delay(kReadIntervalMs > 1000 ? 50 : kReadIntervalMs);
}
