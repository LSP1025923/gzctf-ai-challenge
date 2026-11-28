import { ActionIcon, Anchor, Button, Divider, Group, Stack, Text, TextInput, Tooltip } from '@mantine/core'
import { useClipboard } from '@mantine/hooks'
import { useDebouncedCallback, useDebouncedState } from '@mantine/hooks'
import { showNotification } from '@mantine/notifications'
import {
  mdiCheck,
  mdiContentCopy,
  mdiExclamation,
  mdiOpenInNew,
  mdiServerNetwork,
  mdiTransitConnectionVariant,
} from '@mdi/js'
import { Icon } from '@mdi/react'
import { WsrxState } from '@xdsec/wsrx'
import dayjs from 'dayjs'
import duration from 'dayjs/plugin/duration'
import { FC, useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { HandleWsrxError, useWsrx } from '@Components/WsrxProvider'
import { getProxyUrl as getProxyEntry } from '@Utils/Shared'
import { useConfig } from '@Hooks/useConfig'
import { ClientFlagContext, ContainerPortEntry, ContainerPortMappingType } from '@Api'
import classes from '@Styles/InstanceEntry.module.css'
import misc from '@Styles/Misc.module.css'

dayjs.extend(duration)

interface InstanceEntryProps {
  test?: boolean
  label?: string
  context: ClientFlagContext
  disabled?: boolean
  onCreate?: () => void
  onExtend?: () => void
  onDestroy?: () => void
}

interface CountdownProps {
  time?: number | null
  onTimeout?: () => void
  extendEnabled: boolean
  enableExtend: () => void
}

interface EntryRowProps {
  /** Container port this entry belongs to */
  port?: number
  /** Raw entry string from the backend: `guid` for single port, `guid:port` for multi-port proxy */
  entry: string
  isPreview?: boolean
  /** WSRX tunnels already registered for this instance */
  label?: string
  /**
   * Tunnel name shown in the local WSRX client.
   * Multi-port challenges must include the port so tunnels stay distinguishable.
   */
  tunnelLabel?: string
  /** Whether this entry is one of several ports of the same instance */
  multiPort?: boolean
}

const Countdown: FC<CountdownProps> = (props) => {
  const { time, onTimeout, extendEnabled, enableExtend } = props
  const { config } = useConfig()
  const [now, setNow] = useState(dayjs())
  // latch that is never rendered, so a ref is enough
  const timeoutExecuted = useRef(false)
  const end = time ? dayjs(time) : now.add(config.defaultLifetime ?? 120, 'minutes')

  const countdown = dayjs.duration(end.diff(now))

  useEffect(() => {
    if (dayjs() > end) return
    const interval = setInterval(() => setNow(dayjs()), 1000)
    return () => clearInterval(interval)
  }, [])

  useEffect(() => {
    if (!extendEnabled && config.renewalWindow && countdown.asMinutes() < config.renewalWindow) enableExtend()

    const isExpired = countdown.asSeconds() <= 0
    if (isExpired && !timeoutExecuted.current && onTimeout) {
      timeoutExecuted.current = true
      onTimeout()
    }

    if (!isExpired && timeoutExecuted.current) {
      timeoutExecuted.current = false
    }
  }, [countdown, config.renewalWindow, onTimeout])

  return (
    <Text span fw="bold">
      {countdown.asSeconds() > 0 ? countdown.format('HH:mm:ss') : '00:00:00'}
    </Text>
  )
}

const EntryRow: FC<EntryRowProps> = ({ port, entry, isPreview, label, tunnelLabel, multiPort }) => {
  const { wsrx, wsrxState, wsrxOptions } = useWsrx()
  const { config } = useConfig()
  const { t } = useTranslation()
  const clipBoard = useClipboard()

  const [forceShowOriginal, setForceShowOriginal] = useState(false)

  // Multi-port proxy entries are reported as `guid:port`, single-port ones as `guid`.
  const isPlatformProxy =
    config.portMapping === ContainerPortMappingType.PlatformProxy &&
    (/^[0-9a-f-]{36}$/.test(entry) || /^[0-9a-f-]{36}:\d+$/.test(entry))

  const proxyTarget = isPlatformProxy ? getProxyEntry(entry, isPreview) : entry

  const localTraffic = wsrx.list().find((traffic) => traffic.remote === proxyTarget)
  const [localEntry, setLocalEntry] = useState(localTraffic?.local ?? '')

  // is wsrx is ready to use
  const isWsrxUsable = isPlatformProxy && wsrxState === WsrxState.Usable
  // to show original entry
  const useOriginal = !!localTraffic && forceShowOriginal

  useEffect(() => {
    if (!proxyTarget || !isWsrxUsable) return

    const localAddr = wsrxOptions.allowLan ? '0.0.0.0:0' : '127.0.0.1:0'

    const requestProxy = async () => {
      try {
        const traffic = await wsrx.add({
          // WSRX displays this name in its own UI, so the port must be part of it
          // for multi-port challenges.
          label: tunnelLabel ?? label,
          remote: proxyTarget,
          local: localAddr,
        })
        setLocalEntry(traffic.local)
      } catch (err) {
        HandleWsrxError(err, t)
      }
    }

    requestProxy()
  }, [proxyTarget, isWsrxUsable, label, tunnelLabel, wsrxOptions.allowLan])

  const useLocal = isWsrxUsable && !useOriginal
  const entryValue = useLocal ? localEntry : proxyTarget
  const entryIsWss = isPlatformProxy && !useLocal

  const onCopyEntry = () => {
    clipBoard.copy(entryValue)

    showNotification({
      color: 'teal',
      title: entryIsWss ? t('challenge.notification.instance.copied.url.title') : undefined,
      message: entryIsWss
        ? t('challenge.notification.instance.copied.url.message')
        : t('challenge.notification.instance.copied.entry'),
      icon: <Icon path={mdiCheck} size={1} />,
    })
  }

  return (
    <TextInput
      label={
        <Text size="sm" fw="bold">
          {port === undefined
            ? t('challenge.content.instance.entry.label')
            : t('challenge.content.instance.entry.port', { port })}
        </Text>
      }
      description={
        !isPreview ? (
          <Stack gap={0}>
            {multiPort && port !== undefined && (
              <Text span size="sm">
                {t('challenge.content.instance.entry.port_hint', { port })}
              </Text>
            )}
            {isPlatformProxy && (
              <Text span size="sm">
                {t('challenge.content.instance.entry.description.proxy')}
                &nbsp;
                <Anchor href="https://github.com/XDSEC/WebSocketReflectorX/releases" target="_blank" rel="noreferrer">
                  {t('challenge.content.instance.entry.description.anchor')}
                </Anchor>
              </Text>
            )}
          </Stack>
        ) : undefined
      }
      leftSection={
        <Icon
          path={mdiServerNetwork}
          size={1}
          data-proxied={(isWsrxUsable && !useOriginal) || undefined}
          className={classes.icon}
        />
      }
      value={entryValue}
      readOnly
      classNames={{ input: misc.ffmono }}
      rightSection={
        <Group gap={2}>
          <Divider orientation="vertical" pr={4} />
          {isWsrxUsable && (
            <Tooltip
              label={
                forceShowOriginal
                  ? t('challenge.button.instance.show.proxied')
                  : t('challenge.button.instance.show.original')
              }
              withArrow
            >
              <ActionIcon onClick={() => setForceShowOriginal((prev) => !prev)}>
                <Icon path={mdiTransitConnectionVariant} size={1} />
              </ActionIcon>
            </Tooltip>
          )}
          <Tooltip label={t('common.button.copy')} withArrow>
            <ActionIcon onClick={onCopyEntry}>
              <Icon path={mdiContentCopy} size={1} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label={t('challenge.content.instance.open.web')} withArrow>
            <ActionIcon
              disabled={entryIsWss}
              component="a"
              href={
                entryIsWss
                  ? '#'
                  : `http://${useLocal && wsrxOptions.allowLan ? entryValue.replace('0.0.0.0', '127.0.0.1') : entryValue}`
              }
              target={entryIsWss ? undefined : '_blank'}
              rel="noreferrer"
            >
              <Icon path={mdiOpenInNew} size={1} />
            </ActionIcon>
          </Tooltip>
        </Group>
      }
      rightSectionWidth={isWsrxUsable ? '6.5rem' : '5rem'}
    />
  )
}

export const InstanceEntry: FC<InstanceEntryProps> = (props) => {
  const { test: isPreview, label, context, disabled, onCreate, onDestroy } = props

  const { config } = useConfig()

  // purely derived from the current context
  const withContainer = !!context.instanceEntry

  const instanceEntry = context.instanceEntry ?? ''

  // Multi-port challenges carry one entry per port; fall back to the single entry for compatibility.
  const entries: ContainerPortEntry[] =
    context.instanceEntries && context.instanceEntries.length > 1
      ? context.instanceEntries
      : [{ port: undefined, entry: instanceEntry }]

  const isMultiPort = entries.length > 1

  const [canExtend, setCanExtend] = useDebouncedState(false, 500)

  const { t } = useTranslation()

  const enableExtend = useDebouncedCallback(() => {
    showNotification({
      color: 'orange',
      title: t('challenge.notification.instance.extend.note.title'),
      message: t('challenge.notification.instance.extend.note.message'),
      icon: <Icon path={mdiExclamation} size={1} />,
    })
    setCanExtend(true)
  }, 100)

  useEffect(() => {
    const countdown = dayjs.duration(dayjs(context.closeTime ?? 0).diff(dayjs()))
    setCanExtend(countdown.asMinutes() < (config.renewalWindow ?? 10))
  }, [context, config.renewalWindow])

  const onExtend = () => {
    if (!canExtend || !props.onExtend) return

    props.onExtend()

    showNotification({
      color: 'teal',
      title: t('challenge.notification.instance.extend.success.title'),
      message: t('challenge.notification.instance.extend.success.message'),
      icon: <Icon path={mdiCheck} size={1} />,
    })

    setCanExtend(false)
  }

  if (!withContainer) {
    return isPreview ? (
      <Text size="md" c="dimmed" fw="bold" pt={30}>
        {t('challenge.content.instance.test.no_container')}
      </Text>
    ) : (
      <Group justify="space-between" wrap="nowrap">
        <Stack align="left" gap={0}>
          <Text size="sm" fw="bold">
            {t('challenge.content.instance.no_container.message')}
          </Text>
          <Text size="xs" c="dimmed" fw="bold">
            {t('challenge.content.instance.no_container.note', {
              min: config.defaultLifetime,
            })}
          </Text>
        </Stack>

        <Button onClick={onCreate} disabled={disabled} loading={disabled}>
          {t('challenge.button.instance.create')}
        </Button>
      </Group>
    )
  }

  return (
    <Stack gap="sm" w="100%">
      {isMultiPort ? (
        <Stack gap="xs">
          {entries.map((item) => (
            <EntryRow
              key={`${item.port ?? 0}-${item.entry ?? ''}`}
              port={item.port}
              entry={item.entry ?? ''}
              isPreview={isPreview}
              label={label}
              multiPort
              tunnelLabel={
                label
                  ? `${label} · ${t('challenge.content.instance.entry.port', { port: item.port ?? '-' })}`
                  : undefined
              }
            />
          ))}
        </Stack>
      ) : (
        <EntryRow
          port={entries[0]?.port}
          entry={instanceEntry}
          isPreview={isPreview}
          label={label}
          // keep the single-port toolbar behaviour identical to previous versions
        />
      )}
      {!isPreview && (
        <Group justify="space-between" wrap="nowrap">
          <Stack align="left" gap={0}>
            <Text size="sm" fw={600}>
              {t('challenge.content.instance.actions.count_down')}
              <Countdown
                time={context.closeTime}
                extendEnabled={canExtend}
                enableExtend={enableExtend}
                onTimeout={onDestroy}
              />
            </Text>
            <Text size="xs" c="dimmed" fw={600}>
              {t('challenge.content.instance.actions.note', { min: config.renewalWindow })}
            </Text>
          </Stack>
          <Group justify="right" wrap="nowrap" gap="xs">
            <Button color="orange" onClick={onExtend} disabled={!canExtend || disabled}>
              {t('challenge.button.instance.extend')}
            </Button>
            <Button color="red" onClick={onDestroy} disabled={disabled}>
              {t('challenge.button.instance.destroy')}
            </Button>
          </Group>
        </Group>
      )}
    </Stack>
  )
}
