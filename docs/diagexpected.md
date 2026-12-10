# DiagExpected: DB de estado esperado

Especificación acordada con el usuario el 2026-12-03 (issue #77). Sustituye al Excel que generaba la versión anterior.

## Qué resuelve

El diagnóstico ampliado del layout de útiles (manual SICAR@GST C18, «Layouts útiles») necesita, por cada componente
de un útil, el estado esperado de sus sensores en cada paso de su secuencia. Se configura en los DB
`DiagExpectedStateSeqNNN_DB` (uno por secuencia, `NNN` = número de secuencia): un miembro del tipo
`typeDiagExpectedState` por componente, con un carácter por paso (`step`, 228 posiciones).

| Componente | Carácter | Significado (texto en la app) | Dónde lo vigila el paso |
|---|---|---|---|
| Detector de pieza (FB421) | `1` | Leyendo | ilockAuto |
| | `0` | Sin leer | ilockAuto |
| | `+` | Pasa a leer | transAuto |
| | `-` | Deja de leer | transAuto |
| Válvula (FB422) | `h` | En reposo (todos sus cilindros) | ilockAuto |
| | `w` | En trabajo (todos sus cilindros) | ilockAuto |
| | `H` | Va a reposo | transAuto |
| | `W` | Va a trabajo | transAuto |
| Los dos | `' '` | Sin vigilar | — |

Para que el diagnóstico coincida con el del DiagAddOn, el esperado tiene que ser exactamente lo que programan las
secuencias.

## Qué componente va con qué DB

Las llamadas a FB421 / FB422 de los FB de `07_Diagnosis/10_Layout_Fixture` (`CallLayoutFixtureNN_FB`) son la asociación
que hace el programador: cada llamada dice sus sensores (`input`, `Z1H…Z8W`) y en `expectedState` el miembro de su DB
(`"DiagExpectedStateSeq006_DB"."++X-PP01"`). El número de secuencia sale del nombre del DB.

- Una estructura por válvula, no por cilindro: la secuencia vigila el estado global de la válvula.
- Dos llamadas al mismo miembro son un error de configuración y se avisa.
- Los DB de estado esperado son los del estándar: no se crean ni se borran, solo se cambia su contenido. Si falta uno al
  que apunta una llamada, se avisa.
- Los miembros de plantilla de un DB sin usar (`Valve#`, `PartPresent#`) no son componentes y no se tocan.

## Cómo se calcula

Para cada paso **automático** (los pasos manuales llevan `#Sequence.limitManual` y se ignoran):

1. Se miran `ilockAuto` (estado) y `transAuto` (tránsito). El PERM no cuenta.
2. Las marcas sumario que llevan a sensores del layout (`PresenciaOK`, `YA-H`, `WeldPos`…) se sustituyen por sus
   condiciones de activación hasta los FB Summary, como hace Sincro Checker (hasta 10 niveles). Negadas no: «NO
   PresenciaOK» no dice qué sensor falta.
3. Se sacan los caminos de la condición (cada forma de que conduzca) y se descartan los imposibles: los que piden una
   señal a 1 y a 0, y los que piden a la vez el reposo y el trabajo de un actuador (Z1H/Z1W de la llamada, o el
   convenio `…-YA-H` / `…-YA-W`).
4. Valor del componente en el paso:
   - Si `transAuto` lo vigila, manda `transAuto` (`+`/`-`, `H`/`W`). Un actuador que se mueve en el paso lleva su estado
     destino negado en `ilockAuto` (para sincronizar solo si aún no ha llegado) y el destino en `transAuto`.
   - Salvo que `ilockAuto` ya lo exija en la posición a la que va (`w` y `W`, `1` y `+`…): ya está allí y vale el
     estado (`w`, `1`). Pasa cuando una marca sumario del trans vuelve a pedir las válvulas por una rama (secuencia 7,
     paso 11 del PLC1). Nunca si algún camino de `ilockAuto` lo pide negado (`NO …-YA-W` o un sensor de trabajo a 0):
     es el actuador que se mueve y vale el tránsito.
   - Una válvula solo tiene estado si se exigen **todos** sus sensores de reposo o de trabajo; un sensor a 0 no cuenta.
   - Todos los caminos piden lo mismo → ese valor.
   - Solo algunos lo piden (ramas en paralelo) y con el mismo valor → ese valor, marcado «sale de una rama» para revisar.
   - Piden valores distintos según **condiciones de modo** (señales que no son sensores ni llevan a ellos, por ejemplo
     `DegradadosActivos` o `TC-…-FP`) → **casilla variante**: en el DB va `' '` y se propone un AWL que escribe el valor
     según el modo.
   - Piden valores distintos según otras cosas, o solo algunos cilindros de la válvula → vacío, «no está claro».

## Pantalla

- **Escanear el PLC desde TIA** (compila el PLC, porque TIA no exporta lo que está sin compilar, y exporta el programa entero a una carpeta temporal que se borra al leerla) o **Abrir
  una carpeta exportada…** (sin conexión).
- Árbol OM → secuencias, con casilla para generar (marcada si hay cambios) y pastillas de errores y de componentes que
  cambian.
- Por secuencia: avisos (llamadas duplicadas, DB que falta), nota si el PLC no tiene su FB de secuencia, aviso de AWL y
  la lista de sensores y válvulas que vigila la secuencia sin objeto de layout, con **Añadir al DB**.
- Tabla componentes × pasos automáticos (válvulas primero, luego detectores), con la columna de nombres fija. Cada
  casilla enseña el carácter que irá al DB. Colores: cambia en el DB (ámbar), sale de una rama (azul), depende del modo
  (violeta), no está claro (borde rojo). Subrayado: cambiado a mano.
- Editar: clic → desplegable con los valores y su texto; o escribir la letra; Supr = sin vigilar. «Volver al
  calculado» por casilla y por fila.
- Por fila: pastilla con los valores que se borran (pasos que no existen o son manuales), «duplicado», «sin llamada»
  (se conserva su valor y se puede quitar del DB), «nuevo», y el botón **AWL** si tiene casillas variantes.
- **Generar XML (N)…** deja los DB marcados en una carpeta, y los FB de layout de esas secuencias con su AWL;
  **Importar en TIA (N)** sobrescribe los DB en el proyecto conectado, mete el AWL en los FB de layout y compila. Hay que
  reinicializar esos DB al cargar en el PLC.
- Lo editado a mano vive hasta generar o importar; antes de volver a escanear se pregunta.

## DB generado

Mismo nombre, número, comentarios y orden de miembros que el original. Cada miembro lleva las 228 posiciones de `step`
escritas: el valor de la tabla en los pasos automáticos y `' '` en el resto (los valores en pasos que no existen se
borran).

## AWL de las casillas variantes

Uno por componente, dentro de la red AWL de su llamada en el FB de layout, justo antes de ella (y de los comentarios que
la encabezan, «--- SENSOR 3 ---»). Los pasos con las mismas condiciones van juntos; si no se cumple ninguna condición, el
paso queda sin vigilar. Empieza con el comentario «// Generacion dinamica de estados del sensor X», el único, y acaba en
una línea vacía.

- **Importar en TIA** exporta en ese momento los FB de layout de las secuencias marcadas, les mete el AWL e importa
  encima; lo demás del FB no cambia. Se reescriben con el AWL de todos sus componentes, también los de secuencias sin
  marcar, para que el FB quede entero al día. **Generar XML** hace lo mismo con los FB leídos al escanear.
- Al volver a generar se quitan los AWL generados antes (se reconocen por su comentario, hasta su línea vacía) y se
  ponen los nuevos: no se duplica nada, y el de un componente que ya no tiene casillas variantes desaparece.
- Las etiquetas (`W001…` para escribir, `M001…` para saltar a la condición siguiente) se numeran seguidas por todo el
  FB, en el orden de las llamadas, saltándose las que el FB ya usa. El botón **AWL** de la fila enseña el mismo código.
- Las señales se escriben como variables globales («"X-DegradadosActivos"», «"DB"."miembro"») o locales («#stat»). Una
  dirección absoluta o con índice no se sabe escribir: ese componente se queda sin AWL y se avisa.
- Probado el 2026-12-10 en el PLC2 (secuencia 97, `CallLayoutFixture28_FB`): importa y compila sin errores.
