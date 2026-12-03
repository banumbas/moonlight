## Блюспейс-артиллерия
bsa-console-title = Управление блюспейс-артиллерией
bsa-console-not-built = Орудие не собрано
bsa-console-build-help = Поставьте [bold]генератор[/bold], [bold]фузор[/bold] и [bold]ствол[/bold] в один ряд, фузором посередине. Мультитулом свяжите фузор с остальными деталями и этой консолью. Для сборки нужна свободная площадка с полом размером 11 на 3 клетки и высоковольтный кабель под фузором.
bsa-console-build = Собрать орудие
bsa-console-targets = Цели
bsa-console-no-targets = Маяки не найдены.
bsa-console-test-sites = Испытательные полигоны
bsa-console-status = Орудие
bsa-console-target = Цель
bsa-console-target-none = Не выбрана
bsa-console-target-value = {$name} ({$location})
bsa-console-charge = Заряд
bsa-console-charge-value = {$percent}%
bsa-console-power = {$received} из {$draw}
bsa-console-cooldown = Перенастройка: {$time}
bsa-console-cooldown-ready = Можно стрелять после зарядки
bsa-console-start-charge = Начать зарядку
bsa-console-stop-charge = Остановить зарядку
bsa-console-fire = ОГОНЬ
bsa-console-fire-confirm = Подтвердить выстрел
bsa-console-notice-built = Орудие собрано.
bsa-console-notice-fired = Выстрел произведён.
bsa-console-notice-cooldown = Орудие ещё перенастраивается.
bsa-console-notice-not-charged = Орудие не заряжено.
bsa-console-notice-no-target = Цель не выбрана.
bsa-console-notice-no-fusor = К консоли не подключён фузор.
bsa-console-notice-missing-parts = Подключите к фузору генератор и ствол.
bsa-console-notice-unanchored = Закрепите на полу все части орудия.
bsa-console-notice-misaligned = Поставьте генератор и ствол в один ряд с фузором посередине.
bsa-console-notice-no-space = Мало места. Для орудия нужна свободная площадка с полом размером 11 на 3 клетки.
bsa-test-site-map-name = Артиллерийский полигон
bsa-test-site-grid-name = Артиллерийский полигон NanoTrasen
signal-port-name-artillery-fusor = Фузор артиллерии
signal-port-description-artillery-fusor = Соединяет фузор с остальными частями артиллерии и консолью управления.
signal-port-name-artillery-link = Связь с артиллерией
signal-port-description-artillery-link = Подключает устройство к фузору артиллерии.
research-technology-bluespace-artillery = Блюспейс-артиллерия
bsa-console-notice-protected = Эта цель защищена от артиллерийского огня.
bsa-admin-alert-ready = {$operator} зарядил и навёл блюспейс-артиллерию на цель «{$target}», {$location}.
bsa-admin-alert-fired = ВЫСТРЕЛ блюспейс-артиллерии. Оператор: {$operator}. Цель: «{$target}», {$location}.
bsa-admin-alert-location = {$place} ({$x}, {$y}) на карте {$map}
bsa-admin-alert-unknown = неизвестно
bsa-admin-links = Переместиться к:
bsa-admin-link-cannon = орудию
bsa-admin-link-target = цели
bsa-admin-link-impact = месту попадания
bsa-admin-link-operator = оператору

## Метеоритный щит
meteor-shield-satellite-examine = Это спутник [color=white]{$designation}[/color]. Он {$active ->
    [true] [color=green]работает[/color]
   *[false] [color=gray]в режиме ожидания[/color]
    }.
meteor-shield-satellite-not-in-space = Спутник работает только в открытом космосе.
meteor-shield-console-title = Управление метеоритным щитом
meteor-shield-console-coverage = Покрытие корпуса
meteor-shield-console-percent = {$percent}%
meteor-shield-console-goal = Цель колонии: {$percent}% покрытия
meteor-shield-console-destroyed = Сбито метеоров: {$count}
meteor-shield-console-satellites = Спутники
meteor-shield-console-no-satellites = Спутники не найдены.
meteor-shield-console-status-active = Работает
meteor-shield-console-status-standby = В режиме ожидания
meteor-shield-console-status-not-in-space = Вне открытого космоса
meteor-shield-console-distance = {$distance} м
meteor-shield-console-activate = Включить
meteor-shield-console-deactivate = Выключить
meteor-shield-console-help = Спутник сбивает метеоры в радиусе 14 клеток, если видит их. В покрытие входят участки корпуса, которые видны работающим спутникам. Расставьте спутники вокруг колонии.

## Сборщик блюспейса
bluespace-harvester-cost = {$cost} очк.
bluespace-harvester-min = МИН
bluespace-harvester-max = МАКС
