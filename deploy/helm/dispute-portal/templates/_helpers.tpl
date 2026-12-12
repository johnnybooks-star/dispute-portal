{{/*
Shared pieces of the chart. Every pod runs as a non-root user with a read-only root file system, no Linux capabilities
and the runtime's default seccomp profile, as in docker compose.
*/}}

{{- define "dispute-portal.fullname" -}}
{{- if contains .Chart.Name .Release.Name -}}
{{- .Release.Name | trunc 50 | trimSuffix "-" -}}
{{- else -}}
{{- printf "%s-%s" .Release.Name .Chart.Name | trunc 50 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}

{{/* Labels on every object. Pass a dict with "root" and "component". */}}
{{- define "dispute-portal.labels" -}}
helm.sh/chart: {{ printf "%s-%s" .root.Chart.Name .root.Chart.Version }}
app.kubernetes.io/managed-by: {{ .root.Release.Service }}
app.kubernetes.io/version: {{ .root.Chart.AppVersion | quote }}
app.kubernetes.io/part-of: dispute-portal
{{ include "dispute-portal.selectorLabels" . }}
{{- end -}}

{{- define "dispute-portal.selectorLabels" -}}
app.kubernetes.io/name: dispute-portal
app.kubernetes.io/instance: {{ .root.Release.Name }}
app.kubernetes.io/component: {{ .component }}
{{- end -}}

{{/* The image for a component: by digest when one is given, else by tag. Pass a dict with "root" and "component". */}}
{{- define "dispute-portal.image" -}}
{{- $digest := dig "image" "digest" "" (index .root.Values .component) -}}
{{- $repository := printf "%s/dispute-portal-%s" .root.Values.image.registry .component -}}
{{- if $digest -}}
{{- printf "%s@%s" $repository $digest -}}
{{- else -}}
{{- printf "%s:%s" $repository (default .root.Chart.AppVersion .root.Values.image.tag) -}}
{{- end -}}
{{- end -}}

{{- define "dispute-portal.secretName" -}}
{{- required "secrets.existingSecret is required: the Secret holding the database passwords and the audit key (see README.md)" .Values.secrets.existingSecret -}}
{{- end -}}

{{/*
A Npgsql connection string for one login. The password is not in it: Kubernetes substitutes $(DATABASE_PASSWORD) from
the environment variable of that name, which comes from the Secret, so it never appears in the pod spec.
Pass a dict with "root" and "user".
*/}}
{{- define "dispute-portal.connectionString" -}}
{{- $db := .root.Values.database -}}
{{- $parts := list
  (printf "Host=%s" (required "database.host is required" $db.host))
  (printf "Port=%v" $db.port)
  (printf "Database=%s" $db.name)
  (printf "Username=%s" .user)
  "Password=$(DATABASE_PASSWORD)"
  (printf "SSL Mode=%s" $db.sslMode)
  "GSS Encryption Mode=Disable" -}}
{{- if $db.caConfigMap -}}
{{- $parts = append $parts "Root Certificate=/etc/dispute-portal/database-ca/ca.pem" -}}
{{- end -}}
{{- join ";" $parts -}}
{{- end -}}

{{/* The password environment variable a connection string refers to. Pass a dict with "root" and "key". */}}
{{- define "dispute-portal.databasePasswordEnv" -}}
- name: DATABASE_PASSWORD
  valueFrom:
    secretKeyRef:
      name: {{ include "dispute-portal.secretName" .root }}
      key: {{ .key }}
{{- end -}}

{{- define "dispute-portal.telemetryEnv" -}}
{{- if .Values.telemetry.otlpEndpoint }}
- name: OTEL_EXPORTER_OTLP_ENDPOINT
  value: {{ .Values.telemetry.otlpEndpoint | quote }}
{{- end }}
{{- end -}}

{{/* Kafka connection for the worker and notifications. Setting names contain dots, which environment names allow. */}}
{{- define "dispute-portal.kafkaEnv" -}}
- name: Kafka__BootstrapServers
  value: {{ required "kafka.bootstrapServers is required" .Values.kafka.bootstrapServers | quote }}
{{- range $key, $value := .Values.kafka.settings }}
- name: {{ printf "Kafka__Settings__%s" $key }}
  value: {{ $value | quote }}
{{- end }}
{{- if .Values.kafka.sasl.enabled }}
- name: Kafka__Settings__sasl.username
  value: {{ required "kafka.sasl.username is required when SASL is on" .Values.kafka.sasl.username | quote }}
- name: Kafka__Settings__sasl.password
  valueFrom:
    secretKeyRef:
      name: {{ include "dispute-portal.secretName" . }}
      key: {{ .Values.secrets.keys.kafkaSaslPassword }}
{{- end }}
{{- end -}}

{{- define "dispute-portal.podSecurityContext" -}}
runAsNonRoot: true
seccompProfile:
  type: RuntimeDefault
{{- end -}}

{{- define "dispute-portal.containerSecurityContext" -}}
allowPrivilegeEscalation: false
readOnlyRootFilesystem: true
capabilities:
  drop: ["ALL"]
{{- end -}}

{{/*
The three probes, on the management port, which answers health and nothing else. Liveness never checks a dependency,
so a database outage takes pods out of rotation without restarting them (ADR-0016). Host: localhost because the
gateway rejects unknown host names and the kubelet calls the pod by IP.
*/}}
{{- define "dispute-portal.probes" -}}
startupProbe:
  httpGet: { path: /health/startup, port: management, httpHeaders: [{ name: Host, value: localhost }] }
  periodSeconds: 5
  failureThreshold: 30
livenessProbe:
  httpGet: { path: /health/live, port: management, httpHeaders: [{ name: Host, value: localhost }] }
  periodSeconds: 10
  timeoutSeconds: 3
  failureThreshold: 3
readinessProbe:
  httpGet: { path: /health/ready, port: management, httpHeaders: [{ name: Host, value: localhost }] }
  periodSeconds: 5
  timeoutSeconds: 3
  failureThreshold: 2
{{- end -}}

{{/* Writable /tmp, and the database CA when one is given. */}}
{{- define "dispute-portal.volumes" -}}
- name: tmp
  emptyDir:
    sizeLimit: 64Mi
{{- if .Values.database.caConfigMap }}
- name: database-ca
  configMap:
    name: {{ .Values.database.caConfigMap }}
{{- end }}
{{- end -}}

{{- define "dispute-portal.volumeMounts" -}}
- name: tmp
  mountPath: /tmp
{{- if .Values.database.caConfigMap }}
- name: database-ca
  mountPath: /etc/dispute-portal/database-ca
  readOnly: true
{{- end }}
{{- end -}}

{{/* Spread replicas across zones and nodes where the cluster has them; never refuse to schedule for it. */}}
{{- define "dispute-portal.scheduling" -}}
topologySpreadConstraints:
  - maxSkew: 1
    topologyKey: topology.kubernetes.io/zone
    whenUnsatisfiable: ScheduleAnyway
    labelSelector:
      matchLabels:
        {{- include "dispute-portal.selectorLabels" . | nindent 8 }}
  - maxSkew: 1
    topologyKey: kubernetes.io/hostname
    whenUnsatisfiable: ScheduleAnyway
    labelSelector:
      matchLabels:
        {{- include "dispute-portal.selectorLabels" . | nindent 8 }}
{{- with .root.Values.nodeSelector }}
nodeSelector:
  {{- toYaml . | nindent 2 }}
{{- end }}
{{- with .root.Values.tolerations }}
tolerations:
  {{- toYaml . | nindent 2 }}
{{- end }}
{{- end -}}

{{/*
A long-running service. Pass a dict with "root", "component", "ports" (a list of name and port), "env" (rendered YAML)
and "drain" (true for services behind a Kubernetes Service, which need a moment to leave its endpoints before stopping).
*/}}
{{- define "dispute-portal.deployment" -}}
{{- $root := .root -}}
{{- $values := index $root.Values .component -}}
{{- $context := dict "root" $root "component" .component -}}
apiVersion: apps/v1
kind: Deployment
metadata:
  name: {{ include "dispute-portal.fullname" $root }}-{{ .component }}
  labels:
    {{- include "dispute-portal.labels" $context | nindent 4 }}
spec:
  {{- if not (dig "autoscaling" "enabled" false $values) }}
  replicas: {{ $values.replicas }}
  {{- end }}
  revisionHistoryLimit: 5
  selector:
    matchLabels:
      {{- include "dispute-portal.selectorLabels" $context | nindent 6 }}
  strategy:
    type: RollingUpdate
    rollingUpdate:
      maxSurge: 25%
      maxUnavailable: 0
  template:
    metadata:
      labels:
        {{- include "dispute-portal.labels" $context | nindent 8 }}
      {{- with $root.Values.podAnnotations }}
      annotations:
        {{- toYaml . | nindent 8 }}
      {{- end }}
    spec:
      serviceAccountName: {{ include "dispute-portal.fullname" $root }}-{{ .component }}
      automountServiceAccountToken: false
      securityContext:
        {{- include "dispute-portal.podSecurityContext" $root | nindent 8 }}
      terminationGracePeriodSeconds: 30
      {{- include "dispute-portal.scheduling" $context | nindent 6 }}
      containers:
        - name: {{ .component }}
          image: {{ include "dispute-portal.image" $context }}
          imagePullPolicy: {{ $root.Values.image.pullPolicy }}
          ports:
            {{- range .ports }}
            - name: {{ .name }}
              containerPort: {{ .port }}
              protocol: TCP
            {{- end }}
          env:
            {{- .env | nindent 12 }}
            {{- include "dispute-portal.telemetryEnv" $root | nindent 12 }}
          {{- include "dispute-portal.probes" $root | nindent 10 }}
          {{- if .drain }}
          lifecycle:
            preStop:
              sleep:
                seconds: 5
          {{- end }}
          resources:
            {{- toYaml $values.resources | nindent 12 }}
          securityContext:
            {{- include "dispute-portal.containerSecurityContext" $root | nindent 12 }}
          volumeMounts:
            {{- include "dispute-portal.volumeMounts" $root | nindent 12 }}
      volumes:
        {{- include "dispute-portal.volumes" $root | nindent 8 }}
{{- end -}}
